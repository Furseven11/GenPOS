using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Catalog;

/// <param name="Id"><see cref="CategoryTree.NoCategory"/> stands for the items without a category.</param>
public sealed record ItemCategory(Guid Id, string Name);

/// <summary>A category as one service sees it.</summary>
/// <param name="Items">Products of this service in it and in its subcategories.</param>
/// <param name="Others">The other services that use it too.</param>
/// <param name="IsHere">False = a name nobody uses yet.</param>
public sealed record ServiceCategory(Guid Id, string Name, string Path, int Depth, int Items, BusinessArea Others, bool IsHere);

/// <summary>Works with categories and their subcategories (at most three levels).</summary>
public static class CategoryTree
{
    /// <summary>As a category to filter by: the items that have none.</summary>
    public static readonly Guid NoCategory = Guid.Empty;

    /// <summary>The top-level categories that hold <paramref name="used"/>, by name. A category that is off is left out.</summary>
    public static IReadOnlyList<Category> TopLevel(IReadOnlyList<Category> all, IEnumerable<Guid> used)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(used);
        var parents = all.ToDictionary(c => c.Id, c => c.ParentId);
        var keep = new HashSet<Guid>();
        foreach (var id in used)
        {
            var top = id;
            for (var i = 0; i < 5 && parents.GetValueOrDefault(top) is { } parent; i++)
            {
                top = parent;
            }

            keep.Add(top);
        }

        return [.. all.Where(c => c.IsActive && c.ParentId is null && keep.Contains(c.Id)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Those of <paramref name="service"/> by their products or by where they were made, with their parents, so the tree stays whole.</summary>
    public static HashSet<Guid> OfService(IReadOnlyList<Category> all, IEnumerable<Guid> used, BusinessArea service)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(used);
        var parents = all.ToDictionary(c => c.Id, c => c.ParentId);
        var keep = new HashSet<Guid>();
        foreach (var id in used.Where(parents.ContainsKey).Concat(all.Where(c => (c.Areas & service) != 0).Select(c => c.Id)))
        {
            for (Guid? at = id; at is { } one && keep.Add(one); at = parents.GetValueOrDefault(one))
            {
            }
        }

        return keep;
    }

    /// <summary>The category with everything below it.</summary>
    public static HashSet<Guid> WithDescendants(IReadOnlyList<Category> all, Guid categoryId)
    {
        ArgumentNullException.ThrowIfNull(all);
        var result = new HashSet<Guid> { categoryId };
        bool added;
        do
        {
            added = false;
            foreach (var c in all.Where(c => c.ParentId is { } p && result.Contains(p) && !result.Contains(c.Id)))
            {
                result.Add(c.Id);
                added = true;
            }
        }
        while (added);

        return result;
    }
}

/// <summary>
/// The category buttons above every list of items (docs/SPRINT-25.md): only the categories that the service really uses,
/// so Computers &amp; gadgets never offers Noodles. Any signed-in user.
/// </summary>
public sealed class ItemCategories(IAuthorizationService authorization, ICategoryRepository categories, IProductRepository products, BusinessAreas areas,
    IBrandRepository brands)
{
    /// <param name="area">The service the list belongs to; null = every service.</param>
    /// <param name="stockOnly">Only counted items (stock, deliveries, counts).</param>
    public async Task<IReadOnlyList<ItemCategory>> ListAsync(BusinessArea? area = null, ProductKind kind = ProductKind.Any, bool stockOnly = false,
        CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var used = await products.ListCategoryIdsAsync(actor.TenantId,
            stockOnly ? ProductType.Stock : kind == ProductKind.MenuItems ? ProductType.Menu : null,
            kind == ProductKind.Goods ? ProductType.Menu : null,
            await areas.FilterAsync(actor.TenantId, area, cancellationToken), cancellationToken, actor.BranchId);
        var list = CategoryTree.TopLevel(await categories.ListAsync(actor.TenantId, cancellationToken), used)
            .Select(c => new ItemCategory(c.Id, c.Name)).ToList();
        if (list.Count > 0 && used.Contains(CategoryTree.NoCategory))
        {
            list.Add(new ItemCategory(CategoryTree.NoCategory, "No category"));
        }

        return list;
    }

    /// <summary>
    /// The brands a form of this service offers (docs/SPRINT-44.md): those of its products, and names no product has yet. The usual names that every
    /// business starts with are a store's goods, so the other services leave out the ones nobody uses.
    /// </summary>
    public async Task<IReadOnlySet<Guid>> BrandsOfAsync(BusinessArea area, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var filter = (await areas.FilterAsync(actor.TenantId, area, cancellationToken))!;
        var items = (await products.SearchAsync(new ProductSearch(actor.TenantId, null, null, true, int.MaxValue), cancellationToken)).Where(p => p.BrandId is not null).ToList();
        var here = items.Where(p => filter.Includes(p.Areas)).Select(p => p.BrandId!.Value).ToHashSet();
        var anywhere = items.Select(p => p.BrandId!.Value).ToHashSet();
        return (await brands.ListAsync(actor.TenantId, cancellationToken))
            .Where(b => here.Contains(b.Id) || (!anywhere.Contains(b.Id) && IsOffered(area, b.Name, brands: true))).Select(b => b.Id).ToHashSet();
    }

    private static bool IsOffered(BusinessArea area, string name, bool brands) => area == BusinessArea.Store || !BuiltInCatalog.NamesOf(brands).Contains(name);

    /// <summary>The categories a service manages (docs/SPRINT-39.md): those made in it, those its products use, and everything above them.</summary>
    /// <param name="all">Also the names no service uses yet, so one of them can be taken instead of made again.</param>
    public async Task<IReadOnlyList<ServiceCategory>> OfServiceAsync(BusinessArea area, bool all = false, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var filter = (await areas.FilterAsync(actor.TenantId, area, cancellationToken))!;
        var list = (await categories.ListAsync(actor.TenantId, cancellationToken)).Where(c => c.IsActive).ToList();
        var items = (await products.SearchAsync(new ProductSearch(actor.TenantId, null, null, false, int.MaxValue), cancellationToken))
            .Where(p => p.CategoryId is not null).ToList();
        var here = CategoryTree.OfService(list, items.Where(p => filter.Includes(p.Areas)).Select(p => p.CategoryId!.Value), area);
        var anywhere = items.Select(p => p.CategoryId!.Value).ToHashSet();
        var byId = list.ToDictionary(c => c.Id);
        string PathOf(Category c) => c.ParentId is { } p && byId.TryGetValue(p, out var parent) ? $"{PathOf(parent)} › {c.Name}" : c.Name;
        return list.Where(c => here.Contains(c.Id) || (all && c.Areas == BusinessArea.None && IsOffered(area, c.Name, brands: false) && !anywhere.Overlaps(CategoryTree.WithDescendants(list, c.Id))))
            .Select(c =>
            {
                var under = CategoryTree.WithDescendants(list, c.Id);
                var inside = items.Where(p => under.Contains(p.CategoryId!.Value)).ToList();
                var others = inside.Aggregate(c.Areas, (sum, p) => sum | p.Areas) & filter.Active & ~area;
                return new ServiceCategory(c.Id, c.Name, PathOf(c), c.Depth, inside.Count(p => filter.Includes(p.Areas)), others, here.Contains(c.Id));
            })
            .OrderBy(c => c.Path, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Every item of a category with its subcategories, for lists that are already on screen (a count sheet, today's menu).</summary>
    public async Task<IReadOnlySet<Guid>> ItemsOfAsync(Guid categoryId, CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var ids = await WithSubcategoriesAsync(categoryId, cancellationToken);
        var found = await products.SearchAsync(new ProductSearch(actor.TenantId, null, null, true, int.MaxValue, CategoryIds: ids), cancellationToken);
        return found.Select(p => p.Id).ToHashSet();
    }

    /// <summary>The category and everything below it, as a filter for a search.</summary>
    public async Task<IReadOnlyCollection<Guid>> WithSubcategoriesAsync(Guid categoryId, CancellationToken cancellationToken = default) =>
        CategoryTree.WithDescendants(await categories.ListAsync(authorization.RequireSignedIn().TenantId, cancellationToken), categoryId);
}
