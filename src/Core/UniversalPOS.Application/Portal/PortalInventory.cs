using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Portal;

/// <param name="From">The first day, and <paramref name="To"/> the last; they win over the period.</param>
public sealed record PortalInventoryFilter(Guid? StoreId, PortalPeriodKind Period, DateOnly? From, DateOnly? To, PortalItemFilter Items, InventoryShow Show);

/// <param name="Report">Everything that matches the filter; the totals are from it.</param>
/// <param name="Rows">What <see cref="PortalInventoryFilter.Show"/> leaves.</param>
/// <param name="OwnDates">The owner chose the dates, so none of the periods is on.</param>
public sealed record PortalInventoryView(IReadOnlyList<PortalStore> Stores, PortalStore? Store, PortalPeriodKind Period, bool OwnDates, DateOnly From, DateOnly To,
    DateOnly Today, PortalFilterChoices Filter, InventoryShow Show, InventoryValueReport Report, IReadOnlyList<InventoryValueRow> Rows);

/// <summary>The Inventory value report on the owner portal (docs/SPRINT-52.md), by the same calculation as on a counter.</summary>
public sealed class PortalInventoryHandler(IPortalInventoryQueries inventory, IPortalQueries queries, PortalItemFilters filters, IClock clock)
{
    public const int PageSize = 100;

    /// <summary>No business has stock from before this. It also keeps a half-typed year from being used.</summary>
    public static readonly DateOnly FirstDay = new(2020, 1, 1);

    public async Task<PortalInventoryView> GetAsync(PortalActor actor, PortalInventoryFilter filter, CancellationToken ct = default)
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
        var own = filter.From is { } f && filter.To is { } t && f >= FirstDay && f <= t && t <= today;
        if (own)
        {
            (from, to) = (filter.From!.Value, filter.To!.Value);
        }

        var (choices, query) = await filters.ResolveAsync(actor, filter.Items, ct);
        var places = await filters.PlacesAsync(actor, ct);
        if (store is not null)
        {
            query = query with { NotSoldHere = places.NotSoldAt(store.Id) };
        }

        var (fromUtc, toUtc) = (PortalPeriod.ToUtc(from, zone), PortalPeriod.ToUtc(to.AddDays(1), zone));
        var facts = await inventory.FactsAsync(actor.TenantId, store?.Id, query, fromUtc, toUtc, ct);

        // In one service only its own stock counts; for the whole business all of them together, as on the Stock page.
        var listed = facts.Items.Select(i => i.ProductId).ToHashSet();
        bool Here(StockPlace p) => listed.Contains(p.ProductId) && (query.Service is not { } service || places.Of(p.ProductId, service) == p.Area);
        var flows = facts.Flows.Where(x => Here(x.Place)).ToList();
        var changed = InventoryValue.NeedCosts(flows);
        var costs = changed.Count == 0 ? new Dictionary<StockPlace, decimal>()
            : InventoryValue.CostsAfter(await inventory.CostsAsync(actor.TenantId, store?.Id, changed.Select(p => p.ProductId).ToHashSet(), toUtc, ct));
        var report = InventoryValue.Build(facts.Items, facts.Balances.Where(b => Here(b.Place)), flows, costs, facts.Counted);
        return new PortalInventoryView(stores, store, filter.Period, own, from, to, today, choices, filter.Show, report, report.Only(filter.Show));
    }

    /// <summary>The table as a file that opens in Excel, with every row of the filter.</summary>
    public static byte[] ToCsv(PortalInventoryView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        static string N(decimal v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        static string M(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        void Line(params string[] cells) => sb.AppendLine(string.Join(',', cells));
        Line([.. InventoryValue.Columns.Select(PortalMonthlyExportHandler.Cell), "Cost per unit", "Value"]);
        foreach (var r in view.Rows)
        {
            Line(PortalMonthlyExportHandler.Cell(r.Name), PortalMonthlyExportHandler.Cell(r.Sku), PortalMonthlyExportHandler.Cell(r.Unit ?? string.Empty),
                r.IsOut ? "Out of stock" : string.Empty, N(r.Beginning), N(r.Added), N(r.Sold), N(r.OutReturn), N(r.Ending), r.Actual is { } a ? N(a) : string.Empty,
                r.Variance is { } v ? N(v) : string.Empty, r.Cost is { } c ? N(c) : "No cost", M(r.Value));
        }

        Line(["Total", .. Enumerable.Repeat(string.Empty, InventoryValue.Columns.Count), M(view.Rows.Sum(r => r.Value))]);
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }
}
