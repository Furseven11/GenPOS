using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>A priced cart with the domain drafts the checkout turns into a sale.</summary>
/// <param name="Places">Per product the service whose stock and price count (docs/SPRINT-39.md).</param>
internal sealed record PricingResult(PricedCart Cart, IReadOnlyList<SaleLineDraft> Drafts, Money SaleDiscount, SalesSettings Settings,
    Compliance.SpecialResolution? Special = null, Domain.Food.DeliveryChannel? Channel = null,
    IReadOnlyList<IngredientUse>? Ingredients = null, GadgetCart? Gadgets = null, IReadOnlyDictionary<Guid, BusinessArea>? Places = null)
{
    /// <summary>Per cart line the drafts it is sold as: more than one when bundles were used (docs/SPRINT-50.md).</summary>
    public IReadOnlyList<(int Start, int Count)> Spans { get; init; } = [];
}

/// <summary>What the cart's recipes take out of the stock, per ingredient in its base unit (docs/SPRINT-12.md §5).</summary>
internal sealed record IngredientUse(Guid ProductId, Guid BaseUnitId, Quantity Quantity, BusinessArea Place);

/// <summary>
/// Prices a cart from the database every time: store price in force, quantity breaks and the price mode, overrides,
/// discounts, VAT from the tax category's rate in force. The till's preview and the checkout use the same code.
/// </summary>
public sealed partial class CartPricer(
    IProductRepository products,
    IUnitRepository units,
    ITaxRepository taxes,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IPriceBreakRepository priceBreaks,
    IStockRepository stock,
    ISalesSettingsRepository salesSettings,
    Compliance.SpecialDiscountResolver specialResolver,
    Compliance.ComplianceService compliance,
    IFoodSettingsRepository foodSettings,
    Licensing.LicenceGate licences,
    IMenuAvailabilityRepository menuAvailability,
    ICategoryRepository categories,
    IBusinessSettingsStore businessSettings,
    IRecipeRepository recipes,
    IGadgetRepository gadgets,
    IBranchRepository branches,
    IUserRepository users,
    StoreOrders.StoreHolds storeHolds,
    IClock clock)
{
    internal async Task<PricingResult> PriceAsync(Actor actor, CartInput cart, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cart);
        if (cart.Lines.Count > Sale.MaxLines)
        {
            throw new ValidationException($"A sale can have at most {Sale.MaxLines} lines.");
        }

        var settings = await salesSettings.GetAsync(actor.TenantId, ct);
        if (cart.Lines.Count == 0)
        {
            return new PricingResult(new PricedCart([], 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, settings.DiscountLimitPercent, false), [], Money.Zero,
                settings);
        }

        var now = clock.UtcNow;
        var special = cart.Special is null ? null : await specialResolver.ResolveAsync(actor, cart.Special, ct);
        // A counter registered as non-VAT charges no VAT: with a zero rate nothing is split off, and SC/PWD take no VAT exemption.
        var nonVat = await compliance.RegistrationAsync(actor.DeviceId, now, ct) is { VatRegistered: false };
        var capLeft = special?.Request.BnpcCapRemaining.Amount ?? 0m;
        var ids = cart.Lines.Select(l => l.ProductId).Distinct().ToList();
        var productMap = (await products.ListByIdsAsync(ids, ct)).Where(p => p.TenantId == actor.TenantId).ToDictionary(p => p.Id);
        var unitMap = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id);
        var lists = await priceLists.ListAsync(actor.TenantId, ct);
        var book = new PriceBook(lists, actor.BranchId);
        var defaultList = book.Default;
        var servicesOn = Catalog.BusinessAreas.Active(await ModulesAsync(actor.TenantId, ct));
        var places = productMap.ToDictionary(p => p.Key, p => ServiceRules.Place(ServiceOf(cart, p.Value.Areas, servicesOn), p.Value.Areas, servicesOn));
        var priceRows = (await prices.ListForProductsAsync(ids, ct)).ToLookup(p => (p.ProductId, p.UnitId));
        var breakRows = (await priceBreaks.ListForProductsAsync(ids, ct)).ToLookup(b => (b.ProductId, b.UnitId));
        var taxCategories = (await taxes.ListCategoriesAsync(actor.TenantId, ct)).ToDictionary(t => t.Id);
        var taxRates = await taxes.ListRatesAsync(actor.TenantId, ct);
        var balances = await stock.ListAtAsync(actor.BranchId, places, ct);
        var soldOut = productMap.Values.Any(p => p.Type == ProductType.Menu)
            ? await menuAvailability.ListSoldOutAsync(actor.BranchId, ct)
            : new HashSet<Guid>();

        // An order that is already open keeps its prices and service charge, also after its module was switched off.
        var isOrder = cart.Lines.Any(l => l.OrderLineId is not null);
        var needsFood = cart.OrderType != OrderType.None || cart.Lines.Any(l => l.AddOnOf is not null || l.MealId is not null);
        var food = !needsFood ? null
            : isOrder ? (await foodSettings.GetAsync(actor.TenantId, ct)) with { Enabled = true }
            : await licences.FoodAsync(foodSettings, actor.TenantId, ct);
        var fast = cart.FastFood ? await FastSettingsAsync(actor.TenantId, ct) : null;
        CheckFast(cart);
        var addOns = cart.Lines.Any(l => l.AddOnOf is not null || l.MealId is not null)
            ? new AddOnContext(food!, fast, (await categories.ListAsync(actor.TenantId, ct)).ToDictionary(c => c.Id, c => c.ParentId))
            : null;
        if (cart.OrderType != OrderType.None && food is not { Enabled: true })
        {
            // Dine-in, take-out and delivery belong to the Carinderia till; a store sale never carries them.
            throw new ValidationException("Dine-in, take-out and delivery need food service switched on (App settings › Carinderia and restaurant).");
        }

        var extras = await GadgetsAsync(actor, cart, now, ct);
        var channel = Channel(food, cart);
        var pickMode = special?.Request.Split == Domain.Compliance.GroupSplit.PickItems;
        if (!pickMode && cart.Lines.Any(l => l.Picks is { Count: > 0 }))
        {
            throw new ValidationException("Items are ticked for SC/PWD only when the group discount is by picked items.");
        }

        var drafts = new List<SaleLineDraft>();
        var sharable = new List<bool>();
        var split = new List<IReadOnlyList<PricePart>?>();
        var meta = new List<(CartLineInput Input, Product Product, UnitOfMeasure Unit, string? BreakHint, IReadOnlyList<UnitChoice> Units, IReadOnlyList<ActiveBreak> Breaks)>();
        decimal maxPercent = 0;
        var hasOverride = false;
        for (var i = 0; i < cart.Lines.Count; i++)
        {
            var input = cart.Lines[i];
            if (!productMap.TryGetValue(input.ProductId, out var product))
            {
                throw new ValidationException("A product in the cart was not found.");
            }

            if (!product.IsActive)
            {
                throw new ValidationException($"{product.Name} is inactive and can't be sold.");
            }

            if (!product.HasUnit(input.UnitId) || !unitMap.TryGetValue(input.UnitId, out var unit))
            {
                throw new ValidationException($"{product.Name}: this unit is not set up for the product.");
            }

            var isSize = product.SizeUnitIds.Contains(unit.Id);
            if (!isSize && unit.Id == product.BaseUnitId && input.AddOnOf is null && input.OrderLineId is null && product.SizeUnitIds.Any())
            {
                throw new ValidationException($"{product.Name} is sold by size. Choose the size.");
            }

            // A dish already on an open order stays on it when it runs out later; new items can't be added.
            if (product.Type == ProductType.Menu && soldOut.Contains(product.Id) && input.OrderLineId is null)
            {
                throw new ValidationException($"{product.Name} is sold out. Tick it available on Today's menu to sell it.");
            }

            var lineNote = input.Note?.Trim();
            if (lineNote is { Length: > SaleLine.NoteMaxLength })
            {
                throw new ValidationException($"{product.Name}: a note is at most {SaleLine.NoteMaxLength} characters.");
            }

            var qty = Validate(product, unit, input.Quantity);
            var mealPart = MealPartPrice(cart, i, product, unit, addOns);
            var addOnPrice = input.AddOnOf is null ? null : mealPart ?? AddOnPrice(cart, i, product, productMap, addOns!);
            var mealName = MealName(cart, i, product, addOns);
            var retail = defaultList is null
                ? null
                : book.Resolve(priceRows[(product.Id, unit.Id)], places[product.Id], now);
            var agreed = AgreedPrice(extras, cart, i, product, qty);
            if (retail is null && addOnPrice is null && agreed is null)
            {
                throw new ValidationException($"{product.Name} has no price for {product.UnitLabel(unit.Id, unitMap)}. Set one on the product screen.");
            }

            var fixedAmount = addOnPrice ?? agreed;
            var active = defaultList is null || fixedAmount is not null
                || !PriceBook.HasQuantityPrices(retail, places[product.Id], ServiceRules.Home(product.Areas, servicesOn))
                ? []
                : PriceBreaks.InForce(breakRows[(product.Id, unit.Id)].Where(b => b.PriceListId == defaultList.Id), now);
            var listPrice = retail?.Amount ?? new Money(SaleMath.Centavos(fixedAmount!.Value));
            var (price, source) = fixedAmount is { } fixedPrice
                ? (new Money(SaleMath.Centavos(fixedPrice)), agreed is null ? LinePriceSource.AddOn : LinePriceSource.Agreed)
                : PriceBreaks.Apply(retail!.Amount, active, qty, cart.PriceMode);

            // A delivery channel's own price list replaces store prices and quantity breaks (add-ons priced by their group keep that price).
            if (channel is not null && addOnPrice is null)
            {
                var (channelPrice, changed) = channel.PriceFor(product.Id, unit.Id == product.BaseUnitId, retail!.Amount);
                if (changed)
                {
                    (price, source, listPrice, active) = (channelPrice, LinePriceSource.Channel, channelPrice, []);
                }
            }

            // A meal part has its price inside the meal, so only the channel's markup is added to it.
            if (channel is not null && mealPart is not null && channel.PriceFor(product.Id, false, price) is { Changed: true } raised)
            {
                (price, listPrice, source) = (raised.Price, raised.Price, LinePriceSource.Channel);
            }

            if (addOnPrice is not null && input.OverridePrice is not null)
            {
                throw new ValidationException($"{product.Name}: the add-on price comes from the add-on group and can't be changed here.");
            }

            if (input.OverridePrice is { } overridePrice)
            {
                if (!product.AllowPriceOverride)
                {
                    throw new ValidationException($"{product.Name}: the price can't be changed at the till.");
                }

                if (overridePrice < 0)
                {
                    throw new ValidationException($"{product.Name}: a price can't be negative.");
                }

                price = new Money(SaleMath.Centavos(overridePrice));
                source = LinePriceSource.Override;
                hasOverride = true;
            }

            // Whole bundles at their set price, the rest at the normal price (docs/SPRINT-50.md).
            var parts = fixedAmount is null && source is LinePriceSource.Retail ? PriceBreaks.Split(price, active, qty) : null;
            if (parts is not null)
            {
                source = LinePriceSource.Bundle;
            }

            var gross = parts is null ? SaleMath.Gross(price, qty) : new Money(parts.Sum(p => p.Gross.Amount));

            // A line that gets the special discount takes no other discount (no double discount).
            var picked = input.Picks is { Count: > 0 };
            var getsSpecial = special is not null && ((product.ScPwdQualified && special.Rule.QualifiedPercent > 0 && (!pickMode || picked))
                                                      || (product.Bnpc && special.Request.BnpcPercent > 0 && capLeft > 0));
            if (getsSpecial && !product.ScPwdQualified)
            {
                capLeft -= Math.Min(capLeft, gross.Amount);
            }

            var discount = getsSpecial ? Money.Zero : Rule(() => SaleMath.Discount(gross, input.Discount, input.DiscountPercent));
            if (gross.Amount > 0 && discount.Amount > 0)
            {
                maxPercent = Math.Max(maxPercent, discount.Amount * 100m / gross.Amount);
            }

            var category = taxCategories.GetValueOrDefault(product.TaxCategoryId);
            var rate = nonVat ? 0m : TaxRate.InForce(taxRates.Where(r => r.TaxCategoryId == product.TaxCategoryId), now)?.Rate ?? 0m;
            var tracks = product.Type == ProductType.Stock;
            var unitCost = tracks && balances.TryGetValue(product.Id, out var b) ? b.AverageCost : Money.Zero;
            var name = isSize ? $"{product.ReceiptName} ({unit.Name})" : product.ReceiptName;
            drafts.Add(new SaleLineDraft(product.Id, product.Sku, name, unit.Id, product.UnitLabel(unit.Id, unitMap), qty,
                new Quantity(qty.Value * product.QuantityInBase(unit.Id).Value), price, listPrice, source, discount, product.TaxCategoryId,
                category?.Kind ?? TaxKind.Vat, rate, tracks, unitCost, product.ScPwdQualified, product.Bnpc, product.Returnable,
                string.IsNullOrEmpty(lineNote) ? null : lineNote, input.AddOnOf + 1, picked ? input.Picks : null, MealName: mealName,
                Gadget: LineGadget(extras, cart, input, product)));
            sharable.Add(!getsSpecial);
            split.Add(parts);
            var choices = product.Units
                .OrderBy(u => u.QuantityInBase)
                .Where(u => unitMap.ContainsKey(u.UnitId))
                .Select(u => new UnitChoice(u.UnitId, product.UnitLabel(u.UnitId, unitMap), u.QuantityInBase.Value, unitMap[u.UnitId].DecimalPlaces))
                .ToList();
            meta.Add((input, product, unit, BreakHint(active.Count == 0 ? active : PriceBreaks.Cheaper(active, retail!.Amount)), choices, active));
        }

        var ingredients = await IngredientsAsync(actor, cart, drafts, productMap, servicesOn, ct);

        var (sold, spans) = Sold(drafts, split);
        if (sold.Count > Sale.MaxLines)
        {
            throw new ValidationException($"A sale can have at most {Sale.MaxLines} lines.");
        }

        var lineBase = Enumerable.Range(0, drafts.Count).Where(i => sharable[i])
            .Sum(i => sold.Skip(spans[i].Start).Take(spans[i].Count).Sum(d => d.Gross.Amount) - drafts[i].LineDiscount.Amount);
        var saleDiscount = Rule(() => SaleMath.Discount(new Money(lineBase), cart.SaleDiscount, cart.SaleDiscountPercent));
        if (lineBase > 0 && saleDiscount.Amount > 0)
        {
            maxPercent = Math.Max(maxPercent, saleDiscount.Amount * 100m / lineBase);
        }

        var (computed, totals) = Rule(() => SaleMath.Compute(sold, saleDiscount, special?.Request));
        if (special is not null && food is { Enabled: true } && cart.OrderType is OrderType.TakeOut or OrderType.Delivery)
        {
            // A fast order's extras ("extra cheese") belong to their item and are not items of their own; a meal's side and drink are.
            var counted = cart.FastFood
                ? drafts.Where((_, i) => cart.Lines[i].AddOnOf is null || IsMealPart(cart, i, addOns)).ToList()
                : drafts;
            CheckTakeOutCap(food, special, counted, computed);
        }

        // Service charge (Sprint 08e Step 3): one line after the items, worked out on the items before or after SC/PWD.
        decimal serviceCharge = 0;
        string? serviceLabel = null;
        if (food is not null && !cart.FastFood && food.ServiceChargeApplies(cart.OrderType))
        {
            var baseAmount = food.ServiceChargeAfterSpecial
                ? computed.Sum(c => c.Net.Amount)
                : computed.Sum(c => c.Gross.Amount - c.LineDiscount.Amount - c.SaleDiscountShare.Amount);
            serviceCharge = SaleMath.Centavos(baseAmount * food.ServiceChargePercent / 100m);
            if (serviceCharge > 0)
            {
                var draft = await ServiceChargeDraftAsync(actor, food, serviceCharge, taxCategories, taxRates, unitMap, nonVat, now, ct);
                serviceLabel = draft.Name;
                sold.Add(draft);
                (computed, totals) = Rule(() => SaleMath.Compute(sold, saleDiscount, special?.Request));
            }
        }

        // Pieces set aside for accepted QR orders are not for this cart, unless it is that order.
        var setAside = await storeHolds.ReadAsync(actor.DeviceId, cart.StoreOrderId, ct);

        // Stock warning per product: the whole cart's base quantity against what the store shows on hand.
        var wanted = sold.Where(d => d.TracksStock).GroupBy(d => d.ProductId).ToDictionary(g => g.Key, g => g.Sum(d => d.QuantityInBase.Value));
        var lines = new List<PricedLine>();
        for (var i = 0; i < meta.Count; i++)
        {
            var d = drafts[i];
            var (input, product, unit, hint, choices, breaks) = meta[i];
            var of = computed.Skip(spans[i].Start).Take(spans[i].Count).ToList();
            string? warning = null;
            if (d.TracksStock)
            {
                var onHand = balances.TryGetValue(d.ProductId, out var bal) ? bal.OnHand.Value : 0m;
                var held = extras.HeldForOthers.GetValueOrDefault(d.ProductId) + setAside.GetValueOrDefault((d.ProductId, places[d.ProductId]));
                if (wanted[d.ProductId] > onHand - held)
                {
                    var baseCode = unitMap.TryGetValue(product.BaseUnitId, out var bu) ? bu.Code : string.Empty;
                    warning = $"Only {onHand.ToString("#,##0.###", CultureInfo.InvariantCulture)} {baseCode} on hand"
                              + (held > 0 ? $", {held.ToString("#,##0.###", CultureInfo.InvariantCulture)} reserved for customers" : string.Empty);
                }
            }

            lines.Add(new PricedLine(i, d.ProductId, d.Sku, d.Name, d.UnitId, d.UnitCode, unit.DecimalPlaces, d.Quantity.Value, d.QuantityInBase.Value,
                d.UnitPrice.Amount, d.ListPrice.Amount, d.PriceSource, of.Sum(c => c.Gross.Amount), of.Sum(c => c.LineDiscount.Amount), of.Sum(c => c.Net.Amount),
                input.Amount, product.AllowPriceOverride, warning, hint, choices, of.Sum(c => c.SpecialDiscount.Amount),
                of.Sum(c => c.VatExemption.Amount), of.Any(c => c.SpecialKind is not null), d.Note, input.AddOnOf, product.Type == ProductType.Menu, d.MealName, IsMealPart(cart, i, addOns),
                extras.On ? product.SerialTracking : Domain.Gadgets.SerialTracking.None, d.Gadget?.Serials, d.Gadget?.Warranty?.Text(extras.Today),
                d.Gadget?.SalespersonName, product.SizeUnitIds.Contains(unit.Id) ? $"{product.Name} ({unit.Name})" : product.Name)
            {
                Parts = split[i],
                Bundles = breaks.Where(b => b.IsBundle).ToList(),
            });
        }

        var complianceSettings = await compliance.SettingsAsync(actor.TenantId, ct);
        string? note = null;
        if (special is not null)
        {
            note = computed.Any(c => c.SpecialKind is not null)
                ? $"{special.Rule.Name}: {special.Name}"
                  + (special.Rule.BnpcPercent > 0
                      ? $" · BNPC left this week ₱{special.Request.BnpcCapRemaining.Amount.ToString("#,##0.00", CultureInfo.InvariantCulture)}"
                      : string.Empty)
                : $"No item in the cart gets the {special.Rule.Name} discount.";
        }

        var priced = new PricedCart(lines, totals.Gross.Amount, totals.LineDiscounts.Amount, totals.SaleDiscount.Amount, totals.Total.Amount,
            totals.VatableSales.Amount, totals.Vat.Amount, totals.VatExemptSales.Amount, totals.ZeroRatedSales.Amount,
            sold.Sum(d => d.Quantity.Value), decimal.Round(maxPercent, 2), settings.DiscountLimitPercent, hasOverride,
            totals.SpecialDiscounts.Amount, totals.VatExemptions.Amount, special?.Rule.Code, note,
            totals.Total.Amount >= complianceSettings.BuyerDetailsThreshold, serviceCharge, serviceLabel, channel?.Name,
            extras.Reservation?.Balance.Amount ?? 0m, extras.Note) { Places = places };
        return new PricingResult(priced, sold, saleDiscount, settings, special, channel, ingredients, extras, places) { Spans = spans };
    }

    /// <summary>The service that sells the cart: told by the kind of till, and on the Sell till by the product.</summary>
    internal static BusinessArea ServiceOf(CartInput cart, BusinessArea product, BusinessArea active) =>
        cart.Service is { } service ? service : cart.FastFood ? BusinessArea.FastFood : cart.OrderType != OrderType.None ? BusinessArea.Carinderia : ServiceRules.OnSellTill(active, product);

    /// <summary>
    /// Take-out and delivery SC/PWD (single-meal rule, configurable): the beneficiaries' items are ticked, at most the set
    /// number of items per person.
    /// </summary>
    private static void CheckTakeOutCap(Domain.Food.FoodSettings food, Compliance.SpecialResolution special, IReadOnlyList<SaleLineDraft> drafts,
        IReadOnlyList<ComputedLine> computed)
    {
        if (food.TakeOutItemsPerBeneficiary == 0 || computed.All(c => c.SpecialKind != Domain.Compliance.SpecialDiscountKind.Qualified))
        {
            return;
        }

        if (special.Request.Split != Domain.Compliance.GroupSplit.PickItems)
        {
            throw new ValidationException(
                $"Take-out and delivery: tick the items each SC/PWD ordered for themselves (at most {food.TakeOutItemsPerBeneficiary} each).");
        }

        var people = special.People;
        for (var b = 0; b < people.Count; b++)
        {
            var count = drafts.Sum(d => d.Picks?.Where(p => p.Beneficiary == b).Sum(p => p.Quantity) ?? 0m);
            if (count > food.TakeOutItemsPerBeneficiary)
            {
                throw new ValidationException(
                    $"Take-out and delivery: {people[b].Name} can get the discount on at most {food.TakeOutItemsPerBeneficiary} items (a single meal).");
            }
        }
    }

    /// <summary>The cart's delivery channel: only on delivery orders, and only an active channel of the food settings.</summary>
    private static Domain.Food.DeliveryChannel? Channel(Domain.Food.FoodSettings? food, CartInput cart)
    {
        if (cart.ChannelOrderId is { Length: > Sale.ChannelOrderIdMaxLength })
        {
            throw new ValidationException($"The delivery app's order number is at most {Sale.ChannelOrderIdMaxLength} characters.");
        }

        if (cart.ChannelId is not { } id)
        {
            return null;
        }

        if (cart.OrderType != OrderType.Delivery)
        {
            throw new ValidationException("Choose Delivery as the order type for a delivery channel.");
        }

        return food?.ChannelList.FirstOrDefault(c => c.Id == id && c.Active)
               ?? throw new ValidationException("That delivery channel was removed or switched off. Choose another one.");
    }

    /// <summary>The service charge line: the built-in SVCCHG product's tax category, ₱ amount as its price, quantity 1.</summary>
    private async Task<SaleLineDraft> ServiceChargeDraftAsync(Actor actor, Domain.Food.FoodSettings food, decimal amount,
        IReadOnlyDictionary<Guid, TaxCategory> taxCategories, IReadOnlyList<TaxRate> taxRates, IReadOnlyDictionary<Guid, UnitOfMeasure> unitMap, bool nonVat,
        DateTimeOffset now, CancellationToken ct)
    {
        var product = await products.GetAsync(food.ServiceChargeProductId!.Value, ct);
        if (product is null || product.TenantId != actor.TenantId || !product.IsActive || !unitMap.TryGetValue(product.BaseUnitId, out var unit))
        {
            throw new ValidationException("The service charge product (SVCCHG) is missing or inactive. Save the food settings again.");
        }

        var category = taxCategories.GetValueOrDefault(product.TaxCategoryId);
        var rate = nonVat ? 0m : TaxRate.InForce(taxRates.Where(r => r.TaxCategoryId == product.TaxCategoryId), now)?.Rate ?? 0m;
        var price = new Money(amount);
        var name = $"Service charge {food.ServiceChargePercent.ToString("0.##", CultureInfo.InvariantCulture)}%";
        return new SaleLineDraft(product.Id, product.Sku, name, unit.Id, unit.Code, new Quantity(1), new Quantity(1), price, price,
            LinePriceSource.ServiceCharge, Money.Zero, product.TaxCategoryId, category?.Kind ?? TaxKind.Vat, rate, false, Money.Zero,
            Returnable: false, ServiceCharge: true);
    }

    /// <summary>The food settings and each category's parent, for add-on and meal checks.</summary>
    private sealed record AddOnContext(Domain.Food.FoodSettings Settings, Domain.Food.FastFoodSettings? Fast, IReadOnlyDictionary<Guid, Guid?> CategoryParents);

    /// <summary>A category and its parents (an add-on group on "Ulam" also covers "Ulam › Pork").</summary>
    internal static IReadOnlyCollection<Guid> CategoryChain(Guid? categoryId, IReadOnlyDictionary<Guid, Guid?> parents)
    {
        var chain = new List<Guid>();
        for (var c = categoryId; c is { } id && !chain.Contains(id) && chain.Count < 10; c = parents.GetValueOrDefault(id))
        {
            chain.Add(id);
        }

        return chain;
    }

    /// <summary>
    /// Checks an add-on line (its item, its group and that the group still offers this product) and returns the group's
    /// price for it, or null when the product's own price applies.
    /// </summary>
    private static decimal? AddOnPrice(CartInput cart, int index, Product product, IReadOnlyDictionary<Guid, Product> productMap, AddOnContext context)
    {
        var input = cart.Lines[index];
        if (input.AddOnOf is not { } parentIndex || parentIndex < 0 || parentIndex >= index || cart.Lines[parentIndex].AddOnOf is not null)
        {
            throw new ValidationException($"{product.Name}: an add-on must follow the item it belongs to.");
        }

        var group = context.Settings.AddOnGroups.FirstOrDefault(g => g.Id == input.AddOnGroupId)
            ?? throw new ValidationException($"{product.Name}: this add-on is no longer offered. Remove it and add it again.");
        var parent = productMap[cart.Lines[parentIndex].ProductId];
        if (!group.AppliesTo(parent.Id, CategoryChain(parent.CategoryId, context.CategoryParents)))
        {
            throw new ValidationException($"{group.Name} is not offered with {parent.Name}.");
        }

        var option = group.Options.FirstOrDefault(o => o.ProductId == product.Id)
            ?? throw new ValidationException($"{product.Name} is not a choice in {group.Name}.");
        var picks = cart.Lines.Count(l => l.AddOnOf == parentIndex && l.AddOnGroupId == group.Id);
        if (picks > group.MaxChoices)
        {
            throw new ValidationException($"{parent.Name}: pick at most {group.MaxChoices} in {group.Name}.");
        }

        return option.Price;
    }

    internal Task<SalesSettings> SettingsAsync(Guid tenantId, CancellationToken ct) => salesSettings.GetAsync(tenantId, ct);

    internal Task<Domain.Licensing.ActiveModules> ModulesAsync(Guid tenantId, CancellationToken ct) => licences.ModulesAsync(foodSettings, tenantId, ct);

    internal Task<Domain.Food.FoodSettings> FoodSettingsAsync(Guid tenantId, CancellationToken ct) => licences.FoodAsync(foodSettings, tenantId, ct);

    /// <summary>"₱100 worth": the quantity of the unit at its current price, rounded to the unit's decimals.</summary>
    internal async Task<decimal> QuantityForAmountAsync(Actor actor, Guid productId, Guid unitId, decimal amount, BusinessArea? service, CancellationToken ct)
    {
        if (amount <= 0)
        {
            throw new ValidationException("Enter an amount more than zero.");
        }

        var priced = await PriceAsync(actor, new CartInput(PriceMode.Auto, [new CartLineInput(productId, unitId, 1)]) { Service = service }, ct);
        var line = priced.Cart.Lines[0];
        if (line.DecimalPlaces == 0)
        {
            throw new ValidationException($"{line.Name} is sold in whole {line.UnitCode}; enter a quantity instead.");
        }

        if (line.UnitPrice <= 0)
        {
            throw new ValidationException($"{line.Name} has no price.");
        }

        var (inBundles, left) = PriceBreaks.ForAmount(new Money(line.UnitPrice), line.Bundles, amount);
        var qty = inBundles.Value + decimal.Round(left / line.UnitPrice, line.DecimalPlaces, MidpointRounding.AwayFromZero);
        if (qty <= 0)
        {
            throw new ValidationException("The amount is too small for one step of this unit.");
        }

        return qty;
    }

    internal static string? BreakHint(IReadOnlyList<ActiveBreak> breaks) =>
        breaks.Count == 0
            ? null
            : string.Join(" · ", breaks.Select(b =>
                b.BundleTotal is { } total
                    ? $"{b.MinQuantity.Value.ToString("0.###", CultureInfo.InvariantCulture)} for ₱{total.Amount.ToString("#,##0.##", CultureInfo.InvariantCulture)}"
                    : $"{b.MinQuantity.Value.ToString("0.###", CultureInfo.InvariantCulture)}+ ₱{b.Price.Amount.ToString("#,##0.##", CultureInfo.InvariantCulture)}"));

    private static Quantity Validate(Product product, UnitOfMeasure unit, decimal quantity)
    {
        if (quantity <= 0)
        {
            throw new ValidationException($"{product.Name}: the quantity must be more than zero.");
        }

        var qty = new Quantity(quantity);
        if (!unit.Allows(qty))
        {
            throw new ValidationException(unit.DecimalPlaces == 0
                ? $"{product.Name}: {unit.Label} is sold in whole numbers."
                : $"{product.Name}: {unit.Label} takes at most {unit.DecimalPlaces} decimals.");
        }

        return qty;
    }

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
