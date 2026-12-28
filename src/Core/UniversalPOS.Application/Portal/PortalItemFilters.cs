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

    public static IReadOnlyList<PortalAreaChoice> Services(BusinessArea active) =>
        BusinessAreas.Each(active).ToList() is { Count: > 1 } each ? each.ConvertAll(a => new PortalAreaChoice(a, BusinessAreas.Title(a))) : [];

    internal async Task<(PortalFilterChoices Choices, PortalItemQuery Query)> ResolveAsync(PortalActor actor, PortalItemFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var active = await ActiveAsync(actor, ct);
        var services = Services(active);
        var service = services.Any(s => s.Area == filter.Service) ? filter.Service : null;
        List<Guid>? only = null;
        if (service is { } show)
        {
            var lists = new AreaFilter(show, active);
            only = (await reports.ProductAreasAsync(actor.TenantId, ct)).Where(p => lists.Includes(PortalBusinesses.AreasOf(p))).Select(p => p.Id).ToList();
        }

        var used = await store.UsedCategoriesAsync(actor.TenantId, only, ct);
        var categories = (await store.CategoriesAsync(actor.TenantId, ct)).Where(c => used.Contains(c.Id)).ToList();
        var chosen = new PortalItemFilter(string.IsNullOrWhiteSpace(filter.Search) ? null : filter.Search.Trim(),
            !filter.NoCategory && categories.Any(c => c.Id == filter.CategoryId) ? filter.CategoryId : null, filter.NoCategory, service);
        return (new PortalFilterChoices(categories, used.Contains(null), services, chosen), new PortalItemQuery(chosen.Search, chosen.CategoryId, chosen.NoCategory, only));
    }
}
