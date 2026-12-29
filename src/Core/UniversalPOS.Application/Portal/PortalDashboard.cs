using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Portal;

/// <summary>The signed-in portal user. Tenant comes from the user record, never from the request.</summary>
public sealed record PortalActor(Guid UserId, Guid TenantId);

public enum PortalPeriodKind
{
    Today,
    Yesterday,
    ThisWeek,
    ThisMonth,
    LastMonth,
}

/// <summary>A reporting period in the business's time zone, as a UTC range [From, To).</summary>
public sealed record PortalPeriod(PortalPeriodKind Kind, DateTimeOffset From, DateTimeOffset To, bool ByHour, string Label)
{
    /// <summary>The periods most pages offer.</summary>
    public static readonly IReadOnlyList<PortalPeriodKind> Usual =
        [PortalPeriodKind.Today, PortalPeriodKind.Yesterday, PortalPeriodKind.ThisWeek, PortalPeriodKind.ThisMonth];

    public static PortalPeriodKind Parse(string? value) => value?.ToLowerInvariant() switch
    {
        "yesterday" => PortalPeriodKind.Yesterday,
        "week" => PortalPeriodKind.ThisWeek,
        "month" => PortalPeriodKind.ThisMonth,
        "lastmonth" => PortalPeriodKind.LastMonth,
        _ => PortalPeriodKind.Today,
    };

    public static string Key(PortalPeriodKind kind) => kind switch
    {
        PortalPeriodKind.Yesterday => "yesterday",
        PortalPeriodKind.ThisWeek => "week",
        PortalPeriodKind.ThisMonth => "month",
        PortalPeriodKind.LastMonth => "lastmonth",
        _ => "today",
    };

    /// <summary>Weeks start on Monday. "This week/month" end at the end of today, so the chart shows no empty future days.</summary>
    public static PortalPeriod For(PortalPeriodKind kind, DateTimeOffset nowUtc, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(nowUtc, zone);
        var today = DateOnly.FromDateTime(local.DateTime);
        var (start, endExclusive, label) = kind switch
        {
            PortalPeriodKind.Yesterday => (today.AddDays(-1), today, "Yesterday"),
            PortalPeriodKind.ThisWeek => (today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), today.AddDays(1), "This week"),
            PortalPeriodKind.ThisMonth => (new DateOnly(today.Year, today.Month, 1), today.AddDays(1), "This month"),
            PortalPeriodKind.LastMonth => (new DateOnly(today.Year, today.Month, 1).AddMonths(-1), new DateOnly(today.Year, today.Month, 1), "Last month"),
            _ => (today, today.AddDays(1), "Today"),
        };
        return new PortalPeriod(kind, ToUtc(start, zone), ToUtc(endExclusive, zone), endExclusive.DayNumber - start.DayNumber == 1, label);
    }

    /// <summary>The whole period before this one: the day before, last week (Monday to Sunday) or last month.</summary>
    public PortalPeriod Before(TimeZoneInfo zone)
    {
        var start = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(From, zone).DateTime);
        var (from, label) = Kind switch
        {
            PortalPeriodKind.Yesterday => (start.AddDays(-1), "The day before"),
            PortalPeriodKind.ThisWeek => (start.AddDays(-7), "Last week"),
            PortalPeriodKind.ThisMonth => (start.AddMonths(-1), "Last month"),
            PortalPeriodKind.LastMonth => (start.AddMonths(-1), "The month before"),
            _ => (start.AddDays(-1), "Yesterday"),
        };
        return new PortalPeriod(Kind, ToUtc(from, zone), ToUtc(start, zone), ByHour, label);
    }

    public static DateTimeOffset ToUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    public static TimeZoneInfo Zone(string? id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(string.IsNullOrWhiteSpace(id) ? BusinessProfile.DefaultTimeZone : id);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById(BusinessProfile.DefaultTimeZone);
        }
    }
}

/// <summary>Something on the dashboard that needs the owner (orange): a device not uploading, parked records, a block.</summary>
public sealed record PortalAttention(string Kind, string Text, string Link);

/// <summary>
/// The period before, to compare with. The totals stop at the same point in time (yesterday until this hour, last week until
/// this weekday), so a day that has just started is not shown as a drop. The chart has the whole earlier period.
/// </summary>
public sealed record PortalComparison(string Label, decimal NetSales, int SalesCount, IReadOnlyList<PortalSalesBucket> Chart)
{
    public decimal AverageSale => SalesCount == 0 ? 0m : Math.Round(NetSales / SalesCount, 2);

    /// <summary>Change as a fraction (0.12 = 12% up); null when there is nothing to compare with.</summary>
    public static decimal? Change(decimal now, decimal before) => before <= 0 ? null : (now - before) / before;
}

public sealed record PortalDashboardView(
    string BusinessName,
    IReadOnlyList<PortalStore> Stores,
    PortalStore? Store,
    PortalPeriod Period,
    TimeZoneInfo Zone,
    int SalesCount,
    decimal NetSales,
    decimal Discounts,
    int VoidCount,
    decimal VoidAmount,
    decimal AverageSale,
    IReadOnlyList<PortalSalesTotals> ByStore,
    IReadOnlyList<PortalSalesTotals> ByDevice,
    IReadOnlyList<PortalSalesBucket> Chart,
    IReadOnlyList<PortalAttention> Attention,
    PortalProfit Profit,
    IReadOnlyList<PortalPaymentTotal> Payments,
    PortalComparison Before);

/// <summary>Owner dashboard (read-only): totals, per store, per device, a chart and what needs attention.</summary>
public sealed class PortalDashboardHandler(IPortalQueries queries, IPortalReportQueries reports, IClock clock)
{
    /// <summary>Devices that have not uploaded for this long show under "needs attention".</summary>
    public static readonly TimeSpan QuietDevice = TimeSpan.FromHours(24);

    public async Task<PortalDashboardView> GetAsync(PortalActor actor, Guid? storeId, PortalPeriodKind kind,
        CancellationToken cancellationToken = default)
    {
        var stores = await queries.StoresAsync(actor.TenantId, cancellationToken);
        var store = storeId is { } id ? stores.FirstOrDefault(s => s.Id == id) : null;
        var scope = store?.Id; // an id of another business is ignored: it is simply not in this list
        var zone = PortalPeriod.Zone(store?.TimeZone ?? stores.FirstOrDefault()?.TimeZone);
        var now = clock.UtcNow;
        var period = PortalPeriod.For(kind, now, zone);

        var byStore = await queries.SalesByStoreAsync(actor.TenantId, scope, period.From, period.To, cancellationToken);
        var byDevice = await queries.SalesByDeviceAsync(actor.TenantId, scope, period.From, period.To, cancellationToken);
        var times = await queries.SaleTimesAsync(actor.TenantId, scope, period.From, period.To, cancellationToken);
        var earlier = period.Before(zone);
        var earlierTimes = await queries.SaleTimesAsync(actor.TenantId, scope, earlier.From, earlier.To, cancellationToken);
        var devices = await queries.DevicesAsync(actor.TenantId, cancellationToken);
        var parked = devices.Sum(d => d.Parked);
        var (fromDay, toDay) = PortalReportsHandler.Days(period, zone);
        var profit = PortalProfit.From(await reports.MoneyAsync(actor.TenantId, scope, period.From, period.To, fromDay, toDay, cancellationToken));
        var payments = await reports.PaymentsAsync(actor.TenantId, scope, period.From, period.To, cancellationToken);

        var count = byStore.Sum(s => s.SalesCount);
        var net = byStore.Sum(s => s.NetSales);
        var attention = new List<PortalAttention>();
        foreach (var d in devices.Where(d => !d.IsBlocked && (scope is null || d.StoreId == scope)))
        {
            if (d.LastUploadAt is null)
            {
                attention.Add(new("device", $"{d.Name} ({d.StoreName}) has not uploaded anything yet.", "/devices"));
            }
            else if (now - d.LastSyncAt > QuietDevice)
            {
                attention.Add(new("device", $"{d.Name} ({d.StoreName}) last synced {Ago(now - d.LastSyncAt!.Value)} ago.", "/devices"));
            }
        }

        if (parked > 0)
        {
            attention.Add(new("parked", $"{parked:N0} record(s) were set aside by the server and need a look.", "/devices/parked"));
        }

        if (stores.Count > 1)
        {
            attention.AddRange(PortalTransfers.Attention(PortalTransfers.Fold(
                await reports.TransfersAsync(actor.TenantId, scope, now - PortalTransfers.LookBack, cancellationToken), now)));
        }

        attention.AddRange(PortalGadgets.Attention(PortalGadgets.Fold(
            await reports.StoreEventsAsync(actor.TenantId, scope, now - PortalGadgets.LookBack, cancellationToken), [],
            await reports.SuspectSerialsAsync(actor.TenantId, PortalGadgets.MaxSuspects, cancellationToken), scope, null, now, zone)));

        return new PortalDashboardView(
            await queries.BusinessNameAsync(actor.TenantId, cancellationToken) ?? "Your business",
            stores, store, period, zone, count, net, byStore.Sum(s => s.Discounts), byStore.Sum(s => s.VoidCount),
            byStore.Sum(s => s.VoidAmount), count == 0 ? 0m : Math.Round(net / count, 2), byStore, byDevice,
            Buckets(times, period, zone, now), attention, profit, payments,
            Compare(earlierTimes, earlier, period, zone, now));
    }

    /// <summary>Until when the earlier period counts, so that both have run equally long.</summary>
    public static DateTimeOffset SameTime(PortalPeriod earlier, PortalPeriod current, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentNullException.ThrowIfNull(current);
        var same = earlier.From + (nowUtc - current.From);
        return nowUtc >= current.To || same > earlier.To ? earlier.To : same;
    }

    public static PortalComparison Compare(IReadOnlyList<(DateTimeOffset OccurredAt, decimal Total)> earlierSales, PortalPeriod earlier,
        PortalPeriod current, TimeZoneInfo zone, DateTimeOffset nowUtc)
    {
        var until = SameTime(earlier, current, nowUtc);
        var same = earlierSales.Where(s => s.OccurredAt < until).ToList();
        return new PortalComparison(earlier.Label, same.Sum(s => s.Total), same.Count, Buckets(earlierSales, earlier, zone, nowUtc));
    }

    /// <summary>Hourly buckets for a single day, daily otherwise; empty buckets are kept so the chart has no gaps.</summary>
    public static IReadOnlyList<PortalSalesBucket> Buckets(IReadOnlyList<(DateTimeOffset OccurredAt, decimal Total)> sales, PortalPeriod period,
        TimeZoneInfo zone, DateTimeOffset nowUtc)
    {
        var step = period.ByHour ? TimeSpan.FromHours(1) : TimeSpan.FromDays(1);
        var buckets = new List<PortalSalesBucket>();
        for (var start = period.From; start < period.To; start += step)
        {
            var end = start + step;
            var inBucket = sales.Where(s => s.OccurredAt >= start && s.OccurredAt < end).ToList();
            buckets.Add(new PortalSalesBucket(TimeZoneInfo.ConvertTime(start, zone), inBucket.Sum(s => s.Total), inBucket.Count));
        }

        return buckets;
    }

    public static string Ago(TimeSpan span) => span.TotalDays >= 2 ? $"{(int)span.TotalDays} days"
        : span.TotalHours >= 2 ? $"{(int)span.TotalHours} hours"
        : $"{Math.Max(1, (int)span.TotalMinutes)} minutes";
}
