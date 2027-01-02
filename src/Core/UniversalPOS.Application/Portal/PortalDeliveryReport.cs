using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Portal;

/// <param name="From">The first day, and <paramref name="To"/> the last; they win over the period.</param>
public sealed record PortalDeliveryFilter(Guid? StoreId, PortalPeriodKind Period, DateOnly? From, DateOnly? To, BusinessArea? Service, DeliveryFilter Filter);

/// <param name="Suppliers">Of the deliveries in these dates, before the filter.</param>
/// <param name="Report">What the filter leaves; the totals are from it.</param>
public sealed record PortalDeliveriesView(IReadOnlyList<PortalStore> Stores, PortalStore? Store, PortalPeriodKind Period, bool OwnDates, DateOnly From, DateOnly To, DateOnly Today,
    BusinessArea? Service, IReadOnlyList<PortalAreaChoice> Services, DeliveryFilter Filter, IReadOnlyList<string> Suppliers, DeliveryReport Report, bool Any);

/// <param name="Cancelled">In the branch's time.</param>
public sealed record PortalDeliveryView(DeliveryRow Delivery, PortalStore Store, BusinessArea Service, DateTimeOffset? Cancelled);

/// <summary>The Delivery report on the owner portal (docs/SPRINT-54.md): what every branch received from suppliers, on a counter or here.</summary>
public sealed class PortalDeliveriesHandler(IPortalDeliveryQueries deliveries, IPortalQueries queries, PortalItemFilters filters, IClock clock)
{
    public const int PageSize = 100;

    public async Task<PortalDeliveriesView> GetAsync(PortalActor actor, PortalDeliveryFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        var store = filter.StoreId is { } id ? stores.FirstOrDefault(s => s.Id == id) : null;
        var zone = PortalPeriod.Zone(store?.TimeZone ?? stores.FirstOrDefault()?.TimeZone);
        var now = clock.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var (first, next) = PortalReportsHandler.Days(PortalPeriod.For(filter.Period, now, zone), zone);
        var (from, to) = (first, next.AddDays(-1));
        var own = filter.From is { } f && filter.To is { } t && f >= PortalInventoryHandler.FirstDay && f <= t && t <= today;
        if (own)
        {
            (from, to) = (filter.From!.Value, filter.To!.Value);
        }

        var services = PortalItemFilters.Services(await filters.ActiveAsync(actor, ct));
        var service = services.Any(s => s.Area == filter.Service) ? filter.Service : null;
        var rows = await deliveries.ListAsync(actor.TenantId, store?.Id, service, PortalPeriod.ToUtc(from, zone), PortalPeriod.ToUtc(to.AddDays(1), zone), ct);
        var all = new DeliveryReport([.. rows.Select(r => Row(r, stores.FirstOrDefault(s => s.Id == r.StoreId)))]);
        var chosen = filter.Filter with
        {
            Supplier = string.IsNullOrWhiteSpace(filter.Filter.Supplier) ? null : filter.Filter.Supplier.Trim(),
            Words = string.IsNullOrWhiteSpace(filter.Filter.Words) ? null : filter.Filter.Words.Trim(),
        };
        return new PortalDeliveriesView(stores, store, filter.Period, own, from, to, today, service, services, chosen, all.SupplierNames, all.Only(chosen), all.Rows.Count > 0);
    }

    public async Task<PortalDeliveryView> FindAsync(PortalActor actor, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        return await deliveries.FindAsync(actor.TenantId, id, ct) is { } found && stores.FirstOrDefault(s => s.Id == found.StoreId) is { } store
            ? new PortalDeliveryView(Row(found, store), store, found.Area,
                found.CancelledAt is { } at ? TimeZoneInfo.ConvertTime(at, PortalPeriod.Zone(store.TimeZone)) : null)
            : throw new PortalNotFoundException("This delivery is not in your business.");
    }

    private static DeliveryRow Row(PortalDeliveryRow r, PortalStore? store) =>
        new(r.Id, r.Number, TimeZoneInfo.ConvertTime(r.ReceivedAt, PortalPeriod.Zone(store?.TimeZone)), store?.Name ?? "?", r.OnPortal ? "Owner portal" : r.Counter ?? "A counter", r.OnPortal,
            r.Supplier, r.SupplierId, r.Reference, r.Notes, r.Total, r.Owed, r.Owed > 0 ? r.DueOn : null, r.Lines) { BranchId = r.StoreId };

    /// <summary>A file that opens in Excel: one line per item of every delivery the filter leaves.</summary>
    public static byte[] ToCsv(PortalDeliveriesView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var sb = new StringBuilder();
        Csv.AppendRecord(sb, DeliveryReport.FileColumns(costs: true, branches: true));
        foreach (var row in view.Report.FileRows(costs: true, branches: true))
        {
            Csv.AppendRecord(sb, [.. row.Select(Csv.ProtectText)]);
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }
}
