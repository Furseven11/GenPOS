using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Food;

/// <summary>
/// Recipes of the menu items and their sizes (docs/SPRINT-12.md §5). An ingredient is any stock product; its amount per
/// serving can be given in one of its own units, or in G for a KG product and ML for an L product.
/// </summary>
public sealed class RecipeHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    Licensing.LicenceGate licences,
    IFoodSettingsRepository foodSettings,
    IRecipeRepository recipes,
    IProductRepository products,
    IUnitRepository units,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IStockRepository stock,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const string RecipeSaved = "food.recipe.saved";

    /// <summary>Every menu item, one row per size, with what one serving costs.</summary>
    public async Task<IReadOnlyList<RecipeRow>> ListAsync(string? text = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, null, cancellationToken);
        return await RowsAsync(actor, text, await SeesCostAsync(actor, cancellationToken), cancellationToken);
    }

    internal async Task<IReadOnlyList<RecipeRow>> RowsAsync(Actor actor, string? text, bool withCost, CancellationToken ct)
    {
        var menu = await products.SearchAsync(new ProductSearch(actor.TenantId, string.IsNullOrWhiteSpace(text) ? null : text.Trim(), null, false,
            FoodHandler.MaxMenuItems, ProductType.Menu, Branch: actor.BranchId), ct);
        var saved = (await recipes.ListAsync(actor.TenantId, ct)).ToDictionary(r => (r.ProductId, r.UnitId), r => r.Lines);
        var unitMap = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id);
        var ingredientIds = saved.Values.SelectMany(l => l).Select(l => l.ProductId).Distinct().ToList();
        var costs = await CostsNowAsync(actor, ingredientIds, ct);
        var active = Catalog.BusinessAreas.Active(await licences.ModulesAsync(foodSettings, actor.TenantId, ct));
        var lists = await priceLists.ListAsync(actor.TenantId, ct);
        var book = new PriceBook(lists, actor.BranchId);
        var priceRows = (await prices.ListForProductsAsync(menu.Select(p => p.Id).ToList(), ct)).ToLookup(p => (p.ProductId, p.UnitId));
        var now = clock.UtcNow;
        var rows = new List<RecipeRow>();
        foreach (var p in menu.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var general = saved.GetValueOrDefault((p.Id, p.BaseUnitId)) ?? [];
            var sizes = p.SizeUnitIds.Where(unitMap.ContainsKey).ToList();
            var forItem = new List<RecipeRow>();
            foreach (var unit in sizes.Count > 0 ? sizes : [p.BaseUnitId])
            {
                var own = saved.GetValueOrDefault((p.Id, unit)) ?? [];
                var lines = own.Count > 0 ? own : general;
                forItem.Add(new RecipeRow(p.Id, unit, p.Name, sizes.Count > 0 ? unitMap[unit].Name : null, own.Count > 0, lines.Count,
                    book.Resolve(priceRows[(p.Id, unit)], ServiceRules.Home(p.Areas, active), now)?.Amount.Amount,
                    withCost && lines.Count > 0 ? decimal.Round(lines.Sum(l => l.QuantityInBase * costs.GetValueOrDefault(l.ProductId)), 2) : null));
            }

            if (sizes.Count > 0)
            {
                // The recipe every size uses until it has its own.
                rows.Add(new RecipeRow(p.Id, p.BaseUnitId, p.Name, "All sizes", general.Count > 0, general.Count, null, null));
            }

            rows.AddRange(forItem.OrderBy(r => r.Price ?? decimal.MaxValue));
        }

        return rows;
    }

    public async Task<RecipeView> GetAsync(Guid productId, Guid unitId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, null, cancellationToken);
        var product = await LoadItemAsync(actor, productId, unitId, cancellationToken);
        var saved = (await recipes.ListForProductsAsync(actor.TenantId, [productId], cancellationToken)).ToDictionary(r => r.UnitId, r => r.Lines);
        var unitList = await units.ListAsync(actor.TenantId, cancellationToken);
        var isSize = product.SizeUnitIds.Contains(unitId);
        var lines = saved.GetValueOrDefault(unitId) ?? [];
        var found = (await products.ListByIdsAsync(lines.Select(l => l.ProductId).ToList(), cancellationToken)).ToDictionary(p => p.Id);
        var costs = await CostsAsync(actor, found.Keys.ToList(), cancellationToken);
        var title = isSize ? $"{product.Name} ({unitList.FirstOrDefault(u => u.Id == unitId)?.Name})" : product.Name;
        return new RecipeView(productId, unitId, title,
            lines.Where(l => found.ContainsKey(l.ProductId))
                .Select(l => new IngredientView(l.ProductId, found[l.ProductId].Name, l.UnitId, l.Quantity, UnitsOf(found[l.ProductId], unitList), costs(l.ProductId)))
                .ToList(),
            isSize && lines.Count == 0 && saved.GetValueOrDefault(product.BaseUnitId) is { Count: > 0 }
                ? "This size has no recipe of its own, so it uses the recipe for all sizes. Add ingredients here to give it its own."
                : null)
        {
            Areas = product.Areas & (BusinessArea.Carinderia | BusinessArea.FastFood),
        };
    }

    /// <summary>Stock products to pick as an ingredient.</summary>
    /// <param name="area">Only what these services use; null = every stock product.</param>
    public async Task<IReadOnlyList<IngredientView>> FindIngredientsAsync(string? text, CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? categoryIds = null, BusinessArea? area = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, null, cancellationToken);
        var clean = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (clean is null && categoryIds is null)
        {
            return [];
        }

        var found = await products.SearchAsync(new ProductSearch(actor.TenantId, clean, null, false, categoryIds is null ? 20 : 100, ProductType.Stock,
            Area: area is { } show ? new AreaFilter(show, Catalog.BusinessAreas.Active(await licences.ModulesAsync(foodSettings, actor.TenantId, cancellationToken))) : null,
            CategoryIds: categoryIds, Branch: actor.BranchId), cancellationToken);
        var unitList = await units.ListAsync(actor.TenantId, cancellationToken);
        var costs = await CostsAsync(actor, found.Select(p => p.Id).ToList(), cancellationToken);
        return found.Select(p =>
        {
            var choices = UnitsOf(p, unitList);
            return new IngredientView(p.Id, p.Name, choices[0].UnitId, 1, choices, costs(p.Id));
        }).ToList();
    }

    /// <summary>Saves the recipe of an item or of one size. No ingredients = no recipe of its own.</summary>
    public async Task SaveAsync(SaveRecipeCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, command.ApprovalId, cancellationToken);
        await licences.EnsureFeatureAsync(PlanFeatures.Recipes, cancellationToken);
        var product = await LoadItemAsync(actor, command.ProductId, command.UnitId, cancellationToken);
        var unitList = await units.ListAsync(actor.TenantId, cancellationToken);
        var found = (await products.ListByIdsAsync(command.Lines.Select(l => l.ProductId).Distinct().ToList(), cancellationToken))
            .Where(p => p.TenantId == actor.TenantId).ToDictionary(p => p.Id);
        var lines = command.Lines.Select(l =>
        {
            var p = found.GetValueOrDefault(l.ProductId) ?? throw new ValidationException("An ingredient was not found.");
            if (p.Type != ProductType.Stock)
            {
                throw new ValidationException($"{p.Name} is not a stock product, so it can't be counted as an ingredient.");
            }

            var unit = UnitsOf(p, unitList).FirstOrDefault(u => u.UnitId == l.UnitId) ?? throw new ValidationException($"{p.Name}: choose one of its units.");
            return l.Quantity > 0 ? new RecipeLine(p.Id, l.UnitId, l.Quantity, decimal.Round(l.Quantity * unit.InBase, 4))
                : throw new ValidationException($"{p.Name}: enter how much goes into one serving.");
        }).ToList();

        var now = clock.UtcNow;
        var recipe = await recipes.GetAsync(actor.TenantId, product.Id, command.UnitId, cancellationToken);
        var before = recipe?.Lines ?? [];

        // The dish is cooked from the stock of its own service, so its ingredients are used there too (docs/SPRINT-39.md).
        var cooks = product.Areas & FoodAreas & Catalog.BusinessAreas.Active(await licences.ModulesAsync(foodSettings, actor.TenantId, cancellationToken));
        var joining = found.Values.Where(p => (p.Areas & cooks) != cooks).Select(p => p.Id).ToList();
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (recipe is null)
            {
                recipe = Rule(() => new Recipe(ids.NewId(), actor.TenantId, product.Id, command.UnitId, lines, actor.UserId, now));
                recipes.Add(recipe);
            }
            else
            {
                var r = recipe;
                Rule(() => r.SetLines(lines, actor.UserId, now));
            }

            foreach (var id in joining)
            {
                var p = (await products.GetAsync(id, ct))!;
                Rule(() => p.SetAreas(p.Areas | cooks, now));
                await outbox.EnqueueAsync(Catalog.CatalogEvents.ProductUpdated, "product", p.Id, Catalog.CatalogPayloads.Product(p), ct);
                await auditLog.AppendAsync(Audit(actor, "product.areas_updated", "product", p.Id, new { Areas = p.Areas.ToString() }), ct);
            }

            await outbox.EnqueueAsync(RecipeSaved, "recipe", recipe.Id,
                new { recipe.Id, recipe.TenantId, recipe.ProductId, recipe.UnitId, Lines = lines, recipe.UpdatedBy, recipe.UpdatedAt, recipe.RowVersion }, ct);
            await auditLog.AppendAsync(Audit(actor, RecipeSaved, "recipe", recipe.Id, new { product.Sku, command.UnitId, lines }, new { lines = before }), ct);
        }, cancellationToken);
    }

    /// <summary>The ingredient's units, the small one first: G for a product kept in KG, ML for one kept in L.</summary>
    private static List<IngredientUnit> UnitsOf(Product p, IReadOnlyList<UnitOfMeasure> all)
    {
        var map = all.ToDictionary(u => u.Id);
        var list = p.Units.Where(u => map.ContainsKey(u.UnitId)).OrderBy(u => u.QuantityInBase)
            .Select(u => new IngredientUnit(u.UnitId, p.UnitLabel(u.UnitId, map), u.QuantityInBase.Value)).ToList();
        var small = map.GetValueOrDefault(p.BaseUnitId)?.Code switch
        {
            "KG" => "G",
            "L" => "ML",
            _ => null,
        };
        if (small is not null && all.FirstOrDefault(u => u.Code == small) is { } s && list.All(u => u.UnitId != s.Id))
        {
            list.Insert(0, new IngredientUnit(s.Id, s.Code, 0.001m));
        }

        return list;
    }

    private async Task<Product> LoadItemAsync(Actor actor, Guid productId, Guid unitId, CancellationToken ct)
    {
        var product = await products.GetAsync(productId, ct);
        if (product is null || product.TenantId != actor.TenantId)
        {
            throw new ValidationException("Product not found.");
        }

        if (product.Type != ProductType.Menu)
        {
            throw new ValidationException($"{product.Name} is not a menu item. Only menu items have a recipe.");
        }

        return unitId == product.BaseUnitId || product.SizeUnitIds.Contains(unitId) ? product : throw new ValidationException("That size was removed.");
    }

    private async Task<bool> SeesCostAsync(Actor actor, CancellationToken ct) =>
        (await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, ct)).Has(Permissions.InventoryCostsView);

    /// <summary>Average cost of one base unit, for users who may see costs.</summary>
    private async Task<Func<Guid, decimal?>> CostsAsync(Actor actor, IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        if (!await SeesCostAsync(actor, ct))
        {
            return _ => null;
        }

        var costs = await CostsNowAsync(actor, productIds.ToList(), ct);
        return id => costs.GetValueOrDefault(id);
    }

    /// <summary>What an ingredient costs in the food services; one that was never brought there yet shows what it costs elsewhere in the branch.</summary>
    private async Task<Dictionary<Guid, decimal>> CostsNowAsync(Actor actor, IReadOnlyCollection<Guid> productIds, CancellationToken ct) =>
        (await stock.ListBalancesAsync(actor.BranchId, productIds, ct)).GroupBy(b => b.ProductId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(b => b.AverageCost.Amount > 0).ThenByDescending(b => (b.Area & FoodAreas) != 0)
                .ThenBy(b => b.Area).First().AverageCost.Amount);

    private const BusinessArea FoodAreas = BusinessArea.Carinderia | BusinessArea.FastFood;
}
