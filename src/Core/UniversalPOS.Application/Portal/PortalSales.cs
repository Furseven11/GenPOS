using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Portal;

/// <param name="Service">The service the page is in; null = the whole business.</param>
/// <param name="Services">What the business sells, to choose from; empty with one service.</param>
/// <param name="Totals">Every service with what it sold in the period, voided sales left out; only for the whole business.</param>
/// <param name="Rows">Newest first; inside a service with only its own part of each sale.</param>
public sealed record PortalSalesView(PortalPeriod Period, TimeZoneInfo Zone, IReadOnlyList<PortalStore> Stores, PortalStore? Store, BusinessArea? Service,
    IReadOnlyList<PortalAreaChoice> Services, IReadOnlyList<PortalServiceSales> Totals, IReadOnlyList<PortalServiceSale> Rows);

/// <summary>The sales list of one service, or of all of them (docs/SPRINT-39.md). A sale counts under a service by the rules of the reports.</summary>
public sealed class PortalSalesHandler(IPortalQueries queries, IPortalReportQueries reports, IAccountStore accounts, PortalItemFilters filters, IClock clock)
{
    public const int MaxRows = 500;

    public async Task<PortalSalesView> ListAsync(PortalActor actor, Guid? storeId, PortalPeriodKind kind, BusinessArea? service, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = clock.UtcNow;
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        var store = stores.FirstOrDefault(s => s.Id == storeId);
        var zone = PortalPeriod.Zone(store?.TimeZone ?? stores.FirstOrDefault()?.TimeZone);
        var period = PortalPeriod.For(kind, now, zone);
        var places = await filters.PlacesAsync(actor, ct);
        var services = PortalItemFilters.Services(places.Active);
        // With one service there is nothing to tell apart, and what an earlier service sold is not hidden.
        var one = services.Count == 0 ? null : places.Checked(service);
        var by = PortalBusinesses.SoldBy(one ?? BusinessArea.None, await PortalBusinesses.ActiveAsync(accounts, actor.TenantId, stores, now, ct), places.Products);
        return new PortalSalesView(period, zone, stores, store, one, services,
            one is null && services.Count > 0 ? await reports.ServiceTotalsAsync(actor.TenantId, store?.Id, period.From, period.To, by, ct) : [],
            await reports.ServiceSalesAsync(actor.TenantId, store?.Id, period.From, period.To, by, MaxRows, ct));
    }
}
