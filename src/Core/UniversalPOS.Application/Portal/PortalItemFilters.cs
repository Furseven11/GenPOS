using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Portal;

/// <summary>What the owner narrows an item list to.</summary>
/// <param name="NoCategory">Only items without a category; wins over <paramref name="CategoryId"/>.</param>
/// <param name="Service">One way of selling, e.g. Computers and gadgets.</param>
public sealed record PortalItemFilter(string? Search = null, Guid? CategoryId = null, bool NoCategory = false, BusinessArea? Service = null)
{
    public bool IsEmpty => Search is null && CategoryId is null && !NoCategory && Service is null;
}

/// <param name="Categories">Those with items in the chosen service.</param>
/// <param name="HasUncategorized">Some items of the service have no category.</param>
/// <param name="Services">What the business sells; empty when it is only one, because there is nothing to choose.</param>
/// <param name="Chosen">The filter in use, without a choice that doesn't exist (any more).</param>
public sealed record PortalFilterChoices(IReadOnlyList<PortalNamed> Categories, bool HasUncategorized, IReadOnlyList<PortalAreaChoice> Services, PortalItemFilter Chosen);

/// <summary>The category and service filter of the portal's item lists, with the app's rule for which service lists a product.</summary>
public sealed class PortalItemFilters(IPortalCatalogStore store, IPortalReportQueries reports, IAccountStore accounts, IClock clock)
{
    /// <summary>The services the business has.</summary>
    public async Task<BusinessArea> ActiveAsync(PortalActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var account = await accounts.ForTenantAsync(actor.TenantId, ct);
        return PortalBusinesses.Active(f => account?.Bought(f, clock.UtcNow) ?? true);
    }

    /// <summary>Which service keeps the stock and the price of each product (docs/SPRINT-39.md).</summary>
    internal async Task<PortalPlaces> PlacesAsync(PortalActor actor, CancellationToken ct) =>
        PortalPlaces.Of(await ActiveAsync(actor, ct), await reports.ProductAreasAsync(actor.TenantId, ct));

    public static IReadOnlyList<PortalAreaChoice> Services(BusinessArea active) =>
        BusinessAreas.Each(active).ToList() is { Count: > 1 } each ? each.ConvertAll(a => new PortalAreaChoice(a, BusinessAreas.Title(a))) : [];

    internal async Task<(PortalFilterChoices Choices, PortalItemQuery Query)> ResolveAsync(PortalActor actor, PortalItemFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var places = await PlacesAsync(actor, ct);
        var active = places.Active;
        var services = Services(active);
        var service = services.Any(s => s.Area == filter.Service) ? filter.Service : null;
        List<Guid>? only = null;
        if (service is { } show)
        {
            var lists = new AreaFilter(show, active);
            only = places.Products.Where(p => lists.Includes(p.Value)).Select(p => p.Key).ToList();
        }

        var used = await store.UsedCategoriesAsync(actor.TenantId, only, ct);
        var categories = (await store.CategoriesAsync(actor.TenantId, ct)).Where(c => used.Contains(c.Id)).ToList();
        var chosen = new PortalItemFilter(string.IsNullOrWhiteSpace(filter.Search) ? null : filter.Search.Trim(),
            !filter.NoCategory && categories.Any(c => c.Id == filter.CategoryId) ? filter.CategoryId : null, filter.NoCategory, service);
        return (new PortalFilterChoices(categories, used.Contains(null), services, chosen), new PortalItemQuery(chosen.Search, chosen.CategoryId, chosen.NoCategory, only)
        {
            Service = places.Checked(service), Elsewhere = places.Elsewhere(places.Checked(service)),
        });
    }
}

/// <summary>The services of the business and what each product belongs to, to find whose stock and price count.</summary>
internal sealed class PortalPlaces(BusinessArea active, IReadOnlyDictionary<Guid, BusinessArea> products)
{
    public BusinessArea Active { get; } = active;

    /// <summary>The branches of each product that only some of them sell (docs/SPRINT-44.md).</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> Branches { get; init; } = new Dictionary<Guid, IReadOnlyList<Guid>>();

    public static PortalPlaces Of(BusinessArea active, IReadOnlyList<PortalProductArea> products) => new(active, products.ToDictionary(p => p.Id, PortalBusinesses.AreasOf))
    {
        Branches = products.Where(p => p.SoldAt.Count > 0).ToDictionary(p => p.Id, p => p.SoldAt),
    };

    /// <summary>What this branch doesn't sell.</summary>
    public IReadOnlyCollection<Guid> NotSoldAt(Guid storeId) => Branches.Where(p => !p.Value.Contains(storeId)).Select(p => p.Key).ToList();

    public IReadOnlyDictionary<Guid, BusinessArea> Products { get; } = products;

    /// <summary>The service a page was opened in; the only one when the business has one; null = no service chosen.</summary>
    public BusinessArea? Checked(BusinessArea? service) =>
        ServiceRules.IsOne(Active) ? Active : service is { } s && ServiceRules.IsOne(s) && (Active & s) != 0 ? s : null;

    public BusinessArea Of(Guid product, BusinessArea? service) => ServiceRules.Place(Checked(service), AreasOf(product), Active);

    /// <summary>Where goods that arrive go; the product may not be used there yet (<see cref="ServiceRules.Receives"/>).</summary>
    public BusinessArea Receives(Guid product, BusinessArea? service) => ServiceRules.Receives(Checked(service), AreasOf(product), Active);

    public BusinessArea AreasOf(Guid product) => Products.GetValueOrDefault(product, BusinessArea.Store);

    /// <summary>Products of no active service are listed in every one, but their stock is in their own.</summary>
    public IReadOnlyDictionary<BusinessArea, Guid[]>? Elsewhere(BusinessArea? service) => service is null ? null
        : Products.Where(p => (p.Value & Active) == 0).GroupBy(p => ServiceRules.Home(p.Value, Active), p => p.Key).Where(g => g.Key != service)
            .ToDictionary(g => g.Key, g => g.ToArray());
}
