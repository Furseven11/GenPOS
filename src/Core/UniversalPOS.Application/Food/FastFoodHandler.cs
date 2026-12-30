using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Food;

/// <summary>
/// Fast food and café set-up and reads (docs/SPRINT-12.md §2 and 3): the menu board in the owner's order, sizes with their own
/// prices, meals, and what the choices panel offers for an item. Prices are always worked out again by <see cref="CartPricer"/>.
/// </summary>
public sealed class FastFoodHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    Licensing.LicenceGate licences,
    CartPricer pricer,
    TillService till,
    PriceManagementHandler priceManagement,
    IBusinessSettingsStore settings,
    IMenuAvailabilityRepository availability,
    IProductRepository products,
    ICategoryRepository categories,
    IUnitRepository units,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const string SettingsUpdated = "settings.fastfood.updated";
    public const int MaxSizes = 8;
    private const string NoCategoryName = "Menu";

    public Task<FastFoodSettings> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        pricer.FastSettingsAsync(authorization.RequireSignedIn().TenantId, cancellationToken);

    public async Task SaveSettingsAsync(SaveFastFoodCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, command.ApprovalId, cancellationToken);
        await licences.EnsureFeatureAsync(PlanFeatures.FastFood, cancellationToken);
        var s = command.Settings;
        Rule(s.Validate);
        await CheckProductsAsync(actor, s, cancellationToken);
        var before = await pricer.FastSettingsAsync(actor.TenantId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SaveAsync(actor.TenantId, FastFoodSettings.Key, s, actor.UserId, ct);
            await outbox.EnqueueAsync(SettingsUpdated, "fastfood_settings", actor.TenantId, new { actor.TenantId, Settings = s }, ct);
            await auditLog.AppendAsync(Audit(actor, SettingsUpdated, "fastfood_settings", actor.TenantId, s, before), ct);
        }, cancellationToken);
    }

    private async Task CheckProductsAsync(Actor actor, FastFoodSettings s, CancellationToken ct)
    {
        var parts = s.MealList.SelectMany(m => m.Parts.SelectMany(p => p.Choices.Select(c => (Meal: m, Choice: c)))).ToList();
        var named = s.BoardList.SelectMany(c => c.ProductIds).Concat(s.MealList.SelectMany(m => m.ProductIds)).Concat(parts.Select(p => p.Choice.ProductId))
            .Distinct().ToList();
        var found = (await products.ListByIdsAsync(named, ct)).Where(p => p.TenantId == actor.TenantId).ToDictionary(p => p.Id);
        if (named.Any(id => !found.ContainsKey(id)))
        {
            throw new ValidationException("An item on the menu board or in a meal was not found.");
        }

        var categoryIds = (await categories.ListAsync(actor.TenantId, ct)).Select(c => c.Id).ToHashSet();
        if (s.MealList.SelectMany(m => m.CategoryIds).Any(c => !categoryIds.Contains(c)))
        {
            throw new ValidationException("A category in a meal was not found.");
        }

        foreach (var (meal, c) in parts)
        {
            var p = found[c.ProductId];
            if (!p.HasUnit(c.UnitId) || (c.LargeUnitId is { } l && !p.HasUnit(l)))
            {
                throw new ValidationException($"{meal.Name}: {p.Name} no longer has that size. Choose it again.");
            }

            if (p.SizeUnitIds.Any() && (c.UnitId == p.BaseUnitId || c.LargeUnitId == p.BaseUnitId))
            {
                throw new ValidationException($"{meal.Name}: choose a size of {p.Name}.");
            }
        }
    }

    // ---- Menu board ----
    /// <summary>The board as the cashier sees it. Sold-out items keep their place; inactive ones are left out.</summary>
    public async Task<FastBoardView> BoardAsync(CancellationToken cancellationToken = default) =>
        await BoardForAsync(await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken), cancellationToken);

    /// <summary>The same board for a caller that has checked who is asking: the cashier above, or a paired kiosk (docs/SPRINT-19.md).</summary>
    internal async Task<FastBoardView> BoardForAsync(Actor actor, CancellationToken cancellationToken)
    {
        var s = await pricer.FastSettingsAsync(actor.TenantId, cancellationToken);
        var soldOut = await availability.ListSoldOutAsync(actor.BranchId, cancellationToken);
        if (!s.IsArranged)
        {
            var menu = await products.SearchAsync(new ProductSearch(actor.TenantId, null, null, false, FoodHandler.MaxMenuItems, ProductType.Menu, Branch: actor.BranchId), cancellationToken);
            var names = (await categories.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(c => c.Id, c => c.Name);
            var all = (await till.TilesAsync(actor, menu, soldOut, BusinessArea.FastFood, cancellationToken)).ToDictionary(t => t.ProductId);
            return new FastBoardView(false, menu
                .GroupBy(p => p.CategoryId is { } c && names.ContainsKey(c) ? c : Guid.Empty)
                .Select(g => new BoardCategoryView(g.Key, names.GetValueOrDefault(g.Key) ?? NoCategoryName,
                    g.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => all[p.Id]).ToList()))
                .OrderBy(c => c.Id == Guid.Empty).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList());
        }

        var onBoard = s.BoardList.SelectMany(c => c.ProductIds).Distinct().ToList();
        var active = (await products.ListByIdsAsync(onBoard, cancellationToken)).Where(p => p.TenantId == actor.TenantId && p.IsActive && p.IsSoldAt(actor.BranchId)).ToList();
        var tiles = (await till.TilesAsync(actor, active, soldOut, BusinessArea.FastFood, cancellationToken)).ToDictionary(t => t.ProductId);
        return new FastBoardView(true, s.BoardList
            .Select(c => new BoardCategoryView(c.Id, c.Name, c.ProductIds.Where(tiles.ContainsKey).Select(id => tiles[id]).ToList()))
            .ToList());
    }

    /// <summary>Active products to put on the board or in a meal: menu items first.</summary>
    public async Task<IReadOnlyList<FoodProductRef>> FindItemsAsync(string? text, CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? categoryIds = null)
    {
        var actor = authorization.RequireSignedIn();
        var clean = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        var here = new AreaFilter(BusinessArea.FastFood, Catalog.BusinessAreas.Active(await pricer.ModulesAsync(actor.TenantId, cancellationToken)));
        var menu = await products.SearchAsync(new ProductSearch(actor.TenantId, clean, null, false, 100, ProductType.Menu, null, here, CategoryIds: categoryIds, Branch: actor.BranchId), cancellationToken);
        var other = clean is null && categoryIds is null ? [] : await products.SearchAsync(new ProductSearch(actor.TenantId, clean, null, false, 30, null, ProductType.Menu, here, CategoryIds: categoryIds, Branch: actor.BranchId), cancellationToken);
        return menu.Concat(other).Select(p => new FoodProductRef(p.Id, p.Sku, p.Name)).ToList();
    }

    // ---- Choices ----
    /// <summary>What the choices panel shows when an item is tapped. Meals are offered on the fast order screen only.</summary>
    public async Task<ItemChoicesView> ChoicesForAsync(Guid productId, bool withMeals = true, CancellationToken cancellationToken = default) =>
        await ChoicesForAsync(await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken), productId, withMeals, cancellationToken);

    /// <inheritdoc cref="BoardForAsync"/>
    internal async Task<ItemChoicesView> ChoicesForAsync(Actor actor, Guid productId, bool withMeals, CancellationToken cancellationToken)
    {
        var product = await LoadAsync(actor, productId, cancellationToken);
        var groups = await till.AddOnsForAsync(actor, productId, withMeals ? BusinessArea.FastFood : BusinessArea.Carinderia, cancellationToken);
        var s = withMeals ? await pricer.FastSettingsAsync(actor.TenantId, cancellationToken) : FastFoodSettings.Default;
        var meals = new List<MealOffer>();
        if (s.MealList.Count > 0)
        {
            var parents = (await categories.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(c => c.Id, c => c.ParentId);
            meals = s.MealsFor(product.Id, CartPricer.CategoryChain(product.CategoryId, parents)).ToList();
        }

        var partIds = meals.SelectMany(m => m.Parts).SelectMany(p => p.Choices).Select(c => c.ProductId).Distinct().ToList();
        var partProducts = (await products.ListByIdsAsync(partIds, cancellationToken)).Where(p => p.TenantId == actor.TenantId).ToDictionary(p => p.Id);
        var soldOut = await availability.ListSoldOutAsync(actor.BranchId, cancellationToken);
        var unitMap = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id);
        var priceOf = await PricesAsync(actor, product, withMeals ? BusinessArea.FastFood : BusinessArea.Carinderia, cancellationToken);

        string NameOf(Product p, Guid unitId) => p.SizeUnitIds.Contains(unitId) && unitMap.TryGetValue(unitId, out var u) ? $"{p.Name} ({u.Name})" : p.Name;
        MealChoiceView Choice(MealChoice c)
        {
            var (largeUnit, largePrice) = c.For(true);
            return partProducts.TryGetValue(c.ProductId, out var p)
                ? new MealChoiceView(p.Id, NameOf(p, c.UnitId), c.UnitId, c.Price, largeUnit, NameOf(p, largeUnit), largePrice,
                    !p.IsActive || !p.HasUnit(c.UnitId) || !p.HasUnit(largeUnit) || (p.Type == ProductType.Menu && soldOut.Contains(p.Id)))
                : new MealChoiceView(c.ProductId, "?", c.UnitId, c.Price, largeUnit, "?", largePrice, true);
        }

        var views = meals.Select(m =>
            {
                var parts = m.Parts.Select(p => new MealPartView(p.Id, p.Name, p.Choices.Select(Choice).ToList())).ToList();
                var picks = parts.Select(p => p.Choices.FirstOrDefault(c => !c.Unavailable)).ToList();
                return picks.Any(c => c is null)
                    ? null // a part has nothing left to give, so the meal can't be sold now
                    : new MealView(m.Id, m.Name, picks.Sum(c => c!.Price), m.HasLarge ? picks.Sum(c => c!.LargePrice) : null, parts);
            })
            .Where(m => m is not null).Select(m => m!).ToList();
        return new ItemChoicesView(product.Id, product.Name, product.BaseUnitId, priceOf(product.Id, product.BaseUnitId), Sizes(product, unitMap, priceOf), views, groups);
    }

    // ---- Sizes ----
    public async Task<IReadOnlyList<SizeChoiceView>> GetSizesAsync(Guid productId, CancellationToken cancellationToken = default,
        BusinessArea service = BusinessArea.FastFood)
    {
        var actor = authorization.RequireSignedIn();
        var product = await LoadAsync(actor, productId, cancellationToken);
        return Sizes(product, (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id), await PricesAsync(actor, product, service, cancellationToken));
    }

    /// <summary>
    /// Saves an item's sizes with their prices in one go. A size is a unit of the item that holds one serving; the unit is
    /// created the first time a size name is used and shared by every item ("Medium"). Needs the rights to products and prices.
    /// </summary>
    public async Task SaveSizesAsync(SaveSizesCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.PricesManage, command.ApprovalId, cancellationToken);
        if (!(await permissionResolver.ResolveAsync(actor.ApprovedBy ?? actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.CatalogManage))
        {
            throw new ForbiddenException(Permissions.CatalogManage, "You may not change products.");
        }

        var product = await LoadAsync(actor, command.ProductId, cancellationToken);
        if (product.Type != ProductType.Menu)
        {
            throw new ValidationException($"{product.Name} is not a menu item. Only menu items have sizes; other products have pack sizes.");
        }

        if (command.Sizes.Count > MaxSizes)
        {
            throw new ValidationException($"At most {MaxSizes} sizes.");
        }

        if (command.Sizes.Any(s => s.Price < 0 || s.Price != decimal.Round(s.Price, 2)))
        {
            throw new ValidationException("Each size needs a price of ₱0 or more, in centavos.");
        }

        var all = await units.ListAsync(actor.TenantId, cancellationToken);
        var now = clock.UtcNow;
        var wanted = new List<(UnitOfMeasure Unit, bool IsNew, decimal Price)>();
        foreach (var size in command.Sizes)
        {
            var name = string.IsNullOrWhiteSpace(size.Name) ? throw new ValidationException("Each size needs a name, for example Medium.") : size.Name.Trim();
            var code = CodeOf(name);
            var unit = all.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault(u => u.Code == code);
            if (unit is { DecimalPlaces: > 0 } || unit?.Id == product.BaseUnitId)
            {
                throw new ValidationException($"\"{name}\" is already a unit of measure. Use another name for the size.");
            }

            if (product.HasUnit(unit?.Id ?? Guid.Empty) && !product.SizeUnitIds.Contains(unit!.Id))
            {
                throw new ValidationException($"\"{name}\" is already a pack size of {product.Name}. Use another name for the size.");
            }

            var isNew = unit is null;
            unit ??= Rule(() => new UnitOfMeasure(ids.NewId(), actor.TenantId, code, name, 0, now, actor.UserId));
            if (!unit.IsActive)
            {
                throw new ValidationException($"The unit \"{unit.Name}\" is switched off. Switch it on in Units, or use another name.");
            }

            if (wanted.Any(w => w.Unit.Id == unit.Id || w.Unit.Code == unit.Code))
            {
                throw new ValidationException($"\"{name}\" is listed twice.");
            }

            wanted.Add((unit, isNew, size.Price));
        }

        var old = product.SizeUnitIds.ToList();
        var removed = old.Where(u => wanted.All(w => w.Unit.Id != u)).ToList();
        var inMeal = (await pricer.FastSettingsAsync(actor.TenantId, cancellationToken)).MealList.FirstOrDefault(m => m.Parts.SelectMany(p => p.Choices)
            .Any(c => c.ProductId == product.Id && (removed.Contains(c.UnitId) || (c.LargeUnitId is { } l && removed.Contains(l))
                                                     || (wanted.Count > 0 && c.UnitId == product.BaseUnitId))));
        if (inMeal is not null)
        {
            throw new ValidationException($"{product.Name} is in the {inMeal.Name}. Take it out of the meal first, then change its sizes.");
        }

        var priceOf = await PricesAsync(actor, product, command.Service, cancellationToken);
        var before = old.Select(u => new { Unit = all.FirstOrDefault(x => x.Id == u)?.Name, Price = priceOf(product.Id, u) }).ToList();
        var priceRows = (await prices.ListForProductsAsync([product.Id], cancellationToken)).ToLookup(p => p.UnitId);
        var newLists = new Dictionary<Guid, PriceList>();
        var listOf = new Dictionary<Guid, PriceList>();
        foreach (var (unit, _, _) in wanted)
        {
            var (list, isNew) = await priceManagement.ListForAsync(actor, product, command.Service, priceRows[unit.Id].ToList(), false, now, cancellationToken);
            listOf[unit.Id] = isNew && !newLists.TryAdd(list.Id, list) ? newLists[list.Id] : list;
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            foreach (var list in newLists.Values)
            {
                priceLists.Add(list);
                await outbox.EnqueueAsync(CatalogEvents.PriceListCreated, "price_list", list.Id, CatalogPayloads.PriceList(list), ct);
            }

            foreach (var (unit, isNew, _) in wanted)
            {
                if (isNew)
                {
                    units.Add(unit);
                    await outbox.EnqueueAsync(CatalogEvents.UnitUpserted, "unit", unit.Id, CatalogPayloads.Unit(unit), ct);
                }

                if (!product.HasUnit(unit.Id))
                {
                    Rule(() => product.AddPackSize(unit.Id, new Quantity(1), now));
                }
            }

            foreach (var unit in removed)
            {
                Rule(() => product.RemovePackSize(unit, now));
            }

            if (removed.Count > 0 || wanted.Any(w => !old.Contains(w.Unit.Id)))
            {
                await outbox.EnqueueAsync(CatalogEvents.ProductUpdated, "product", product.Id, CatalogPayloads.Product(product), ct);
            }

            foreach (var (unit, _, amount) in wanted.Where(w => !old.Contains(w.Unit.Id) || priceOf(product.Id, w.Unit.Id) != w.Price))
            {
                var price = Rule(() => new ProductPrice(ids.NewId(), actor.TenantId, listOf[unit.Id].Id, product.Id, unit.Id, new Money(amount), now, now, actor.UserId));
                prices.Add(price);
                await outbox.EnqueueAsync(CatalogEvents.PriceSet, "product_price", price.Id, CatalogPayloads.Price(price, listOf[unit.Id]), ct);
            }

            await auditLog.AppendAsync(Audit(actor, "product.sizes_set", "product", product.Id,
                new { product.Sku, sizes = wanted.Select(w => new { w.Unit.Name, w.Price }) }, before), ct);
        }, cancellationToken);
    }

    /// <summary>The units a meal part can sell this product in: its sizes, or its base unit when it has none.</summary>
    public async Task<MealItemView> MealItemAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        const BusinessArea service = BusinessArea.FastFood;
        var actor = authorization.RequireSignedIn();
        var product = await LoadAsync(actor, productId, cancellationToken);
        var unitMap = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id);
        var priceOf = await PricesAsync(actor, product, service, cancellationToken);
        var sizes = Sizes(product, unitMap, priceOf);
        return new MealItemView(product.Id, product.Name, sizes.Count > 0 ? sizes
            : [new SizeChoiceView(product.BaseUnitId, "One size", priceOf(product.Id, product.BaseUnitId))]);
    }

    // ---- Helpers ----
    /// <summary>Sizes from the lowest price to the highest.</summary>
    private static List<SizeChoiceView> Sizes(Product product, IReadOnlyDictionary<Guid, UnitOfMeasure> unitMap, Func<Guid, Guid, decimal?> priceOf) =>
        product.SizeUnitIds.Where(unitMap.ContainsKey)
            .Select(u => new SizeChoiceView(u, unitMap[u].Name, priceOf(product.Id, u)))
            .OrderBy(s => s.Price ?? decimal.MaxValue).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>Unit codes take letters, digits and hyphens: "Extra large" becomes EXTRA-LARGE.</summary>
    internal static string CodeOf(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name.ToUpperInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
        }

        var code = sb.ToString().Trim('-');
        code = code.Length > 20 ? code[..20].Trim('-') : code;
        return code.Length > 0 ? code : throw new ValidationException($"\"{name}\" can't be used as a size name. Use letters or numbers.");
    }

    private async Task<Func<Guid, Guid, decimal?>> PricesAsync(Actor actor, Product product, BusinessArea service, CancellationToken ct)
    {
        var lists = await priceLists.ListAsync(actor.TenantId, ct);
        var book = new PriceBook(lists, actor.BranchId);
        var place = ServiceRules.Place(service, product.Areas, Catalog.BusinessAreas.Active(await pricer.ModulesAsync(actor.TenantId, ct)));
        var rows = (await prices.ListForProductsAsync([product.Id], ct)).ToLookup(p => (p.ProductId, p.UnitId));
        var now = clock.UtcNow;
        return (id, unit) => book.Resolve(rows[(id, unit)], place, now)?.Amount.Amount;
    }

    private async Task<Product> LoadAsync(Actor actor, Guid productId, CancellationToken ct) =>
        await products.GetAsync(productId, ct) is { } p && p.TenantId == actor.TenantId ? p : throw new ValidationException("Product not found.");
}
