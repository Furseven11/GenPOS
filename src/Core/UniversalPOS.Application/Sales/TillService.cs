using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>Reads for the till: tiles, categories, scan lookup, cart pricing, "₱ amount" quantities. Needs sales.sell.</summary>
public sealed class TillService(
    IAuthorizationService authorization,
    CartPricer pricer,
    IProductRepository products,
    ICategoryRepository categories,
    IUnitRepository units,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IPriceBreakRepository priceBreaks,
    IStockRepository stock,
    ISalesSettingsRepository salesSettings,
    IFoodSettingsRepository foodSettings,
    Licensing.LicenceGate licences,
    IMenuAvailabilityRepository menuAvailability,
    ISerialRepository serials,
    StoreOrders.StoreHolds storeHolds,
    IClock clock)
{
    public const int DefaultTileCount = 60;

    public async Task<PricedCart> PriceAsync(CartInput cart, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        return (await pricer.PriceAsync(actor, cart, cancellationToken)).Cart;
    }

    public async Task<decimal> QuantityForAmountAsync(Guid productId, Guid unitId, decimal amount, CancellationToken cancellationToken = default,
        BusinessArea? service = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        return await pricer.QuantityForAmountAsync(actor, productId, unitId, amount, service, cancellationToken);
    }

    /// <summary>The product and unit of a scanned barcode (a pack barcode gives the pack unit), or null.</summary>
    public async Task<(Guid ProductId, Guid UnitId)?> ScanAsync(string barcode, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        if (string.IsNullOrWhiteSpace(barcode))
        {
            return null;
        }

        var code = barcode.Trim().ToUpperInvariant();
        var product = await products.FindByBarcodeAsync(actor.TenantId, code, cancellationToken);
        if (product is not null)
        {
            ProductLookup.EnsureSoldHere(actor, product);
            return (product.Id, product.Barcodes.First(b => b.Code == code).UnitId);
        }

        // A typed SKU works like a barcode for the base unit.
        var bySku = await products.GetBySkuAsync(actor.TenantId, code, cancellationToken);
        if (bySku is not { IsActive: true })
        {
            return null;
        }

        ProductLookup.EnsureSoldHere(actor, bySku);
        return (bySku.Id, bySku.BaseUnitId);
    }

    /// <summary>
    /// A serial number scanned at the till instead of the box's barcode (Sprint 14): its product, base unit and serial, or null.
    /// A unit that is not for sale comes back too, so checkout can say where it is.
    /// </summary>
    public async Task<(Guid ProductId, Guid UnitId, string Serial)?> ScanSerialAsync(string code, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        string serial;
        try
        {
            serial = Domain.Gadgets.UnitSerial.Normalize(code);
        }
        catch (Domain.Common.DomainException)
        {
            return null;
        }

        var units = await serials.FindAsync(actor.BranchId, serial, cancellationToken);
        if ((units.FirstOrDefault(u => u.CanBeSold) ?? (units.Count > 0 ? units[0] : null)) is not { } unit)
        {
            return null;
        }

        var product = await products.GetAsync(unit.ProductId, cancellationToken);
        if (product is { IsActive: true })
        {
            ProductLookup.EnsureSoldHere(actor, product);
        }

        return product is { IsActive: true } ? (product.Id, product.BaseUnitId, unit.UnitSerial.Text) : null;
    }

    /// <summary>
    /// Top-level categories for the till chips. <paramref name="which"/> keeps only the categories that hold items for that
    /// till: menu items for the Carinderia till, everything else for the Sell till (food service on).
    /// <paramref name="area"/> keeps the Sell till to one service.
    /// </summary>
    public async Task<IReadOnlyList<TillCategory>> ListCategoriesAsync(TillProducts which = TillProducts.All, CancellationToken cancellationToken = default,
        BusinessArea? area = null)
    {
        var actor = authorization.RequireSignedIn();
        var all = await categories.ListAsync(actor.TenantId, cancellationToken);
        if (which == TillProducts.All && area is null)
        {
            return [.. all.Where(c => c.IsActive && c.ParentId is null).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new TillCategory(c.Id, c.Name))];
        }

        var modules = await pricer.ModulesAsync(actor.TenantId, cancellationToken);
        IEnumerable<Guid> used = which == TillProducts.MenuOnly
            ? [.. await products.ListCategoryIdsAsync(actor.TenantId, ProductType.Menu, null, Lists(BusinessArea.Carinderia, modules), cancellationToken, actor.BranchId),
                .. await products.ListCategoryIdsAsync(actor.TenantId, null, ProductType.Menu, CarinderiaGoods, cancellationToken, actor.BranchId)]
            : await products.ListCategoryIdsAsync(actor.TenantId, null, which == TillProducts.ExceptMenu ? ProductType.Menu : null,
                Lists(area ?? SellTill, modules), cancellationToken, actor.BranchId);
        return [.. CategoryTree.TopLevel(all, used).Select(c => new TillCategory(c.Id, c.Name))];
    }

    public async Task<IReadOnlyList<PaymentMethodSetting>> ListPaymentMethodsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await salesSettings.GetAsync(actor.TenantId, cancellationToken)).PaymentMethods.Where(m => m.Active).ToList();
    }

    /// <summary>
    /// The add-on groups offered with a menu item (rice, sauces, set-meal choices), with each choice's price: the group's
    /// price, or the product's own price when the group gives none. Empty when food service is off.
    /// </summary>
    /// <param name="service">The food service that sells it: its prices count.</param>
    public Task<IReadOnlyList<Food.AddOnGroupView>> AddOnsForAsync(Guid productId, CancellationToken cancellationToken = default,
        BusinessArea service = BusinessArea.Carinderia) =>
        AddOnsForAsync(authorization.RequireSignedIn(), productId, service, cancellationToken);

    internal async Task<IReadOnlyList<Food.AddOnGroupView>> AddOnsForAsync(Actor actor, Guid productId, BusinessArea service, CancellationToken cancellationToken)
    {
        var food = await licences.FoodAsync(foodSettings, actor.TenantId, cancellationToken);
        var product = await products.GetAsync(productId, cancellationToken);
        if (!food.Enabled || product is null || product.TenantId != actor.TenantId || food.AddOnGroups.Count == 0)
        {
            return [];
        }

        var parents = (await categories.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(c => c.Id, c => c.ParentId);
        var groups = food.GroupsFor(product.Id, CartPricer.CategoryChain(product.CategoryId, parents)).ToList();
        var ids = groups.SelectMany(g => g.Options).Where(o => o.ProductId is not null).Select(o => o.ProductId!.Value).Distinct().ToList();
        var optionProducts = (await products.ListByIdsAsync(ids, cancellationToken)).Where(p => p.TenantId == actor.TenantId).ToDictionary(p => p.Id);
        var now = clock.UtcNow;
        var lists = await priceLists.ListAsync(actor.TenantId, cancellationToken);
        var book = new PriceBook(lists, actor.BranchId);
        var active = Catalog.BusinessAreas.Active(await pricer.ModulesAsync(actor.TenantId, cancellationToken));
        var priceRows = (await prices.ListForProductsAsync(ids, cancellationToken)).ToLookup(p => (p.ProductId, p.UnitId));
        var soldOut = await menuAvailability.ListSoldOutAsync(actor.BranchId, cancellationToken);
        return groups.Select(g => new Food.AddOnGroupView(g.Id, g.Name, g.MinChoices, g.MaxChoices, g.Options.Select(o =>
            {
                if (o.ProductId is not { } pid)
                {
                    return new Food.AddOnChoiceView(o.Name, null, null, 0m, false);
                }

                if (!optionProducts.TryGetValue(pid, out var p) || !p.IsActive || !p.IsSoldAt(actor.BranchId))
                {
                    return new Food.AddOnChoiceView(o.Name, pid, null, o.Price ?? 0m, true);
                }

                var own = book.Resolve(priceRows[(p.Id, p.BaseUnitId)], ServiceRules.Place(service, p.Areas, active), now);
                var price = o.Price ?? own?.Amount.Amount;
                var unavailable = price is null || (p.Type == ProductType.Menu && soldOut.Contains(p.Id));
                return new Food.AddOnChoiceView(o.Name, pid, p.BaseUnitId, price ?? 0m, unavailable);
            }).ToList()))
            .ToList();
    }

    /// <summary>
    /// Tiles for the search text and category (subcategories included), active products only, by name.
    /// <paramref name="menuOnly"/> lists only menu items that are not sold out (the Carinderia till, Sprint 08e);
    /// <paramref name="exceptMenu"/> leaves menu items out (the Sell till while food service is on).
    /// </summary>
    public async Task<IReadOnlyList<TillTile>> ListTilesAsync(string? text, Guid? categoryId, int take = DefaultTileCount,
        CancellationToken cancellationToken = default, bool menuOnly = false, bool exceptMenu = false, BusinessArea? only = null)
    {
        var actor = authorization.RequireSignedIn();
        take = Math.Clamp(take, 1, 200);
        var modules = await pricer.ModulesAsync(actor.TenantId, cancellationToken);
        var area = menuOnly ? Lists(BusinessArea.Carinderia, modules) : exceptMenu || only is not null ? Lists(only ?? SellTill, modules) : null;
        ProductType? type = menuOnly ? ProductType.Menu : null;
        ProductType? except = exceptMenu && !menuOnly ? ProductType.Menu : null;

        IReadOnlyList<Product> found;
        if (categoryId is { } catId)
        {
            var all = await categories.ListAsync(actor.TenantId, cancellationToken);
            var ids = new HashSet<Guid> { catId };
            foreach (var c in all.Where(c => c.ParentId == catId))
            {
                ids.Add(c.Id);
                foreach (var g in all.Where(x => x.ParentId == c.Id))
                {
                    ids.Add(g.Id);
                }
            }

            var list = new List<Product>();
            foreach (var id in ids)
            {
                list.AddRange(await products.SearchAsync(new ProductSearch(actor.TenantId, text, id, false, take, type, except, area, Branch: actor.BranchId), cancellationToken));
                if (menuOnly)
                {
                    list.AddRange(await products.SearchAsync(Goods(actor, text, id, take), cancellationToken));
                }
            }

            found = list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Take(take).ToList();
        }
        else
        {
            found = await products.SearchAsync(new ProductSearch(actor.TenantId, text, null, false, take, type, except, area, Branch: actor.BranchId), cancellationToken);
            if (menuOnly)
            {
                found = found.Concat(await products.SearchAsync(Goods(actor, text, null, take), cancellationToken))
                    .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Take(take).ToList();
            }
        }

        var soldOut = await menuAvailability.ListSoldOutAsync(actor.BranchId, cancellationToken);
        if (menuOnly)
        {
            // Items the owner put on the fast food menu board are sold there (docs/SPRINT-12.md §2).
            var board = modules is { Food: true, FastFood: true }
                ? (await pricer.FastSettingsAsync(actor.TenantId, cancellationToken)).BoardList.SelectMany(c => c.ProductIds).ToHashSet()
                : [];
            found = found.Where(p => !soldOut.Contains(p.Id) && !board.Contains(p.Id)).ToList();
        }

        var tiles = await TilesAsync(actor, found, soldOut, menuOnly ? BusinessArea.Carinderia : null, cancellationToken);

        // Raw supplies (rice, meat) have no selling price; drinks and the like do.
        return menuOnly ? tiles.Where(t => t.IsMenuItem || t.Price > 0).ToList() : tiles;
    }

    /// <summary>The Sell till serves the store and computers and gadgets; supplies of the food businesses stay out of its tiles.</summary>
    private const BusinessArea SellTill = BusinessArea.Store | BusinessArea.Gadgets;

    /// <summary>Goods marked for the carinderia on purpose, e.g. soft drinks.</summary>
    private static readonly AreaFilter CarinderiaGoods = new(BusinessArea.Carinderia, BusinessArea.All);

    private static AreaFilter Lists(BusinessArea show, Domain.Licensing.ActiveModules modules) => new(show, Catalog.BusinessAreas.Active(modules));

    private static ProductSearch Goods(Actor actor, string? text, Guid? categoryId, int take) =>
        new(actor.TenantId, text, categoryId, false, take, null, ProductType.Menu, CarinderiaGoods, Branch: actor.BranchId);

    /// <summary>The tiles of these products, in the same order. A product with sizes shows its lowest price.</summary>
    /// <param name="service">The food service whose till it is; null = the Sell till, where the product tells the service.</param>
    internal async Task<IReadOnlyList<TillTile>> TilesAsync(Actor actor, IReadOnlyList<Product> found, IReadOnlySet<Guid> soldOut,
        BusinessArea? service, CancellationToken cancellationToken)
    {
        if (found.Count == 0)
        {
            return [];
        }

        var food = await licences.FoodAsync(foodSettings, actor.TenantId, cancellationToken);
        var fast = await pricer.FastSettingsAsync(actor.TenantId, cancellationToken);
        var parents = food.AddOnGroups.Count == 0 && fast.MealList.Count == 0
            ? new Dictionary<Guid, Guid?>()
            : (await categories.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(c => c.Id, c => c.ParentId);
        var now = clock.UtcNow;
        var productIds = found.Select(p => p.Id).ToList();
        var unitMap = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id);
        var lists = await priceLists.ListAsync(actor.TenantId, cancellationToken);
        var book = new PriceBook(lists, actor.BranchId);
        var defaultList = book.Default;
        var on = Catalog.BusinessAreas.Active(await pricer.ModulesAsync(actor.TenantId, cancellationToken));
        var places = found.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => ServiceRules.Place(service ?? ServiceRules.OnSellTill(on, p.Areas), p.Areas, on));
        var priceRows = (await prices.ListForProductsAsync(productIds, cancellationToken)).ToLookup(p => (p.ProductId, p.UnitId));
        var breakRows = (await priceBreaks.ListForProductsAsync(productIds, cancellationToken)).ToLookup(b => (b.ProductId, b.UnitId));
        var balances = await stock.ListAtAsync(actor.BranchId, places, cancellationToken);
        var setAside = await storeHolds.ReadAsync(actor.DeviceId, null, cancellationToken);

        return found.Select(p =>
            {
                var unit = unitMap.GetValueOrDefault(p.BaseUnitId);
                ResolvedPrice? Resolved(Guid unitId) => book.Resolve(priceRows[(p.Id, unitId)], places[p.Id], now);
                decimal? PriceOf(Guid unitId) => Resolved(unitId)?.Amount.Amount;
                var sizes = p.SizeUnitIds.ToList();
                var price = sizes.Count == 0 ? PriceOf(p.BaseUnitId) : sizes.Min(PriceOf);

                // The hint shows the breaks of the largest pack that has any (e.g. sacks), else of the base unit.
                string? hint = null;
                if (defaultList is not null)
                {
                    foreach (var u in p.Units.OrderByDescending(u => u.QuantityInBase))
                    {
                        if (!PriceBook.HasQuantityPrices(Resolved(u.UnitId), places[p.Id], ServiceRules.Home(p.Areas, on)))
                        {
                            continue;
                        }

                        var active = PriceBreaks.InForce(breakRows[(p.Id, u.UnitId)].Where(b => b.PriceListId == defaultList.Id), now);
                        if (active.Count > 0 && PriceOf(u.UnitId) is { } normal)
                        {
                            active = PriceBreaks.Cheaper(active, new Money(normal));
                        }

                        if (active.Count > 0)
                        {
                            hint = $"{unitMap.GetValueOrDefault(u.UnitId)?.Code} {CartPricer.BreakHint(active)}";
                            break;
                        }
                    }
                }

                string? onHand = null;
                var low = false;
                if (p.Type == ProductType.Stock)
                {
                    var b = balances.GetValueOrDefault(p.Id);
                    var qty = b?.OnHand.Value ?? 0m;
                    onHand = $"{qty.ToString("#,##0.###", CultureInfo.InvariantCulture)} {unit?.Code}"
                             + (setAside.GetValueOrDefault((p.Id, places[p.Id])) is > 0 and var held ? $" · {held.ToString("#,##0.###", CultureInfo.InvariantCulture)} held" : string.Empty);
                    low = StockBalance.StatusOf(qty, b?.ReorderLevel.Value ?? 0m) != StockStatus.InStock;
                }

                var isMenu = p.Type == ProductType.Menu;
                var chain = CartPricer.CategoryChain(p.CategoryId, parents);
                var hasAddOns = food.Enabled && food.GroupsFor(p.Id, chain).Any();
                return new TillTile(p.Id, p.Sku, p.Name, p.BaseUnitId, unit?.Code ?? "?", price, onHand, low, p.ImageFile, hint,
                    (unit?.DecimalPlaces ?? 0) > 0, isMenu, isMenu && soldOut.Contains(p.Id), hasAddOns,
                    sizes.Count > 0, fast.MealsFor(p.Id, chain).Any());
            })
            .ToList();
    }
}
