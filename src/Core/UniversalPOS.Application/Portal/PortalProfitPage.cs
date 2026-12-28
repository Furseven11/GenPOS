using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.EServices;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Portal;

/// <summary>Profit of a branch, a business, a counter, a day or everything. The parts always add up: income less costs is gross profit.</summary>
/// <param name="Sales">Sales less returns and VAT.</param>
/// <param name="ServiceCommission">Load, e-wallet and bills commission: income that is on no receipt.</param>
/// <param name="Goods">Recorded cost of the goods sold.</param>
/// <param name="ChannelCommission">What delivery apps keep.</param>
/// <param name="NoCost">The part of <paramref name="Sales"/> with no recorded cost.</param>
public sealed record PortalProfitSum(decimal Sales, decimal ServiceCommission, decimal Goods, decimal ChannelCommission, decimal NoCost = 0)
{
    public static readonly PortalProfitSum Zero = new(0, 0, 0, 0);

    public decimal Income => Sales + ServiceCommission;

    public decimal Costs => Goods + ChannelCommission;

    public decimal Gross => Income - Costs;

    /// <summary>Gross profit as a part of income (0.25 = 25%); null when there is no income.</summary>
    public decimal? Margin => Income <= 0 ? null : Gross / Income;

    public bool IsEmpty => Sales == 0 && ServiceCommission == 0 && Goods == 0 && ChannelCommission == 0 && NoCost == 0;

    public static PortalProfitSum operator +(PortalProfitSum a, PortalProfitSum b) => new(a.Sales + b.Sales, a.ServiceCommission + b.ServiceCommission,
        a.Goods + b.Goods, a.ChannelCommission + b.ChannelCommission, a.NoCost + b.NoCost);

    public static PortalProfitSum operator -(PortalProfitSum a, PortalProfitSum b) => new(a.Sales - b.Sales, a.ServiceCommission - b.ServiceCommission,
        a.Goods - b.Goods, a.ChannelCommission - b.ChannelCommission, a.NoCost - b.NoCost);
}

public enum PortalProfitBusiness
{
    Store,
    Carinderia,
    FastFood,
    Gadgets,
    EWallet,

    /// <summary>Sales whose items the server does not have, so they can't be put under a business.</summary>
    Unsorted,
}

public sealed record PortalBusinessProfit(PortalProfitBusiness Business, PortalProfitSum Sum);

public sealed record PortalBranchProfit(PortalStore Branch, PortalProfitSum Sum, decimal Expenses)
{
    public decimal AfterExpenses => Sum.Gross - Expenses;
}

/// <param name="Device">Null when the device record is gone; its sales still count.</param>
public sealed record PortalCounterProfit(Guid DeviceId, string Name, string BranchName, PortalDevice? Device, PortalProfitSum Sum);

public sealed record PortalDayProfit(DateOnly Day, PortalProfitSum Sum, decimal Expenses)
{
    public decimal AfterExpenses => Sum.Gross - Expenses;
}

public enum NoCostReason
{
    /// <summary>A stock item that the counter sold before it knew any cost, e.g. never received there.</summary>
    NeverReceived,

    /// <summary>A menu item without a recipe, or whose ingredients have no cost.</summary>
    NoRecipe,

    /// <summary>An item that is not counted in stock, so it never has a cost.</summary>
    NotCounted,
}

/// <param name="EstimatedCost">Quantity times the branch's average cost of today. An estimate only; null when there is no cost to go by.</param>
public sealed record PortalNoCostItem(Guid ProductId, string Sku, string Name, NoCostReason Reason, decimal Quantity, decimal Sales, decimal? EstimatedCost);

public sealed record PortalProfitView(
    IReadOnlyList<PortalStore> Stores,
    PortalStore? Store,
    PortalPeriod Period,
    TimeZoneInfo Zone,
    PortalProfitSum Total,
    decimal Expenses,
    decimal GrossBefore,
    string BeforeLabel,
    IReadOnlyList<PortalBusinessProfit> Businesses,
    IReadOnlyList<PortalBranchProfit> Branches,
    IReadOnlyList<PortalCounterProfit> Counters,
    IReadOnlyList<PortalDayProfit> Days,
    IReadOnlyList<PortalNoCostItem> NoCost)
{
    public decimal AfterExpenses => Total.Gross - Expenses;
}

/// <summary>
/// Profit of all counters in one place, by business, branch, counter and day (docs/SPRINT-24.md). Read-only: a sale that was recorded
/// without a cost stays as it is and is pointed out.
/// </summary>
public sealed class PortalProfitHandler(IPortalQueries queries, IPortalReportQueries reports, IAccountStore accounts, IClock clock)
{
    public static readonly IReadOnlyList<PortalPeriodKind> Periods = [.. PortalPeriod.Usual, PortalPeriodKind.LastMonth];

    public async Task<PortalProfitView> GetAsync(PortalActor actor, Guid? storeId, PortalPeriodKind kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (t, ct, now) = (actor.TenantId, cancellationToken, clock.UtcNow);
        var stores = await queries.StoresAsync(t, ct);
        var store = storeId is { } id ? stores.FirstOrDefault(s => s.Id == id) : null; // another business's id is simply not in this list
        var zone = PortalPeriod.Zone(store?.TimeZone ?? stores.FirstOrDefault()?.TimeZone);
        var period = PortalPeriod.For(kind, now, zone);
        var (fromDay, toDay) = PortalReportsHandler.Days(period, zone);

        var (days, expenses) = await reports.ProfitDaysAsync(t, store?.Id, period.From, period.To, fromDay, toDay, zone, ct);
        var lines = await reports.ProfitLinesAsync(t, store?.Id, period.From, period.To, ct);
        var products = (await reports.ProductAreasAsync(t, ct)).ToDictionary(p => p.Id);
        var active = await PortalBusinesses.ActiveAsync(accounts, t, stores, now, ct);
        var devices = (await queries.DevicesAsync(t, ct)).ToDictionary(d => d.Id);

        var earlier = period.Before(zone);
        var (earlierFrom, earlierTo) = PortalReportsHandler.Days(earlier, zone);
        var (before, _) = await reports.ProfitDaysAsync(t, store?.Id, earlier.From, PortalDashboardHandler.SameTime(earlier, period, now),
            earlierFrom, earlierTo, zone, ct);

        // Free items sold for nothing are not "without a cost", and neither is a service: it has none.
        var bare = lines.Where(l => l.BareNet != 0 && Reason(products.GetValueOrDefault(l.ProductId)?.Type) is not null).ToList();
        var total = Sum(days) with { NoCost = bare.Sum(l => l.BareNet) };
        var chosen = store is null ? stores : [store];
        return new PortalProfitView(stores, store, period, zone, total, expenses.Sum(x => x.Amount), Sum(before).Gross, earlier.Label,
            ByBusiness(days, lines, bare, products, active, total),
            chosen.Select(s => new PortalBranchProfit(s,
                Sum(days.Where(d => d.BranchId == s.Id)) with { NoCost = bare.Where(l => l.BranchId == s.Id).Sum(l => l.BareNet) },
                expenses.Where(x => x.BranchId == s.Id).Sum(x => x.Amount))).OrderByDescending(b => b.Sum.Gross).ThenBy(b => b.Branch.Name).ToList(),
            Counters(days, bare, devices, chosen),
            period.ByHour ? [] : Enumerable.Range(0, toDay.DayNumber - fromDay.DayNumber).Select(fromDay.AddDays)
                .Select(day => new PortalDayProfit(day, Sum(days.Where(d => d.Day == day)), expenses.Where(x => x.Day == day).Sum(x => x.Amount)))
                .Reverse().ToList(),
            NoCostItems(bare, products));
    }

    public static NoCostReason? Reason(string? productType) => productType switch
    {
        nameof(ProductType.Menu) => NoCostReason.NoRecipe,
        nameof(ProductType.NonStock) => NoCostReason.NotCounted,
        nameof(ProductType.Service) => null,
        _ => NoCostReason.NeverReceived,
    };

    private static PortalProfitSum Sum(IEnumerable<PortalProfitDay> days) => days.Aggregate(PortalProfitSum.Zero,
        (sum, d) => sum + new PortalProfitSum(d.Net - d.Vat, d.ServiceCommission, d.Cost, d.ChannelCommission));

    private static List<PortalBusinessProfit> ByBusiness(IReadOnlyList<PortalProfitDay> days, IReadOnlyList<PortalProfitLine> lines,
        List<PortalProfitLine> bare, Dictionary<Guid, PortalProductArea> products, Dictionary<Guid, BusinessArea> active, PortalProfitSum total)
    {
        var sums = new Dictionary<PortalProfitBusiness, PortalProfitSum>();
        void Add(PortalProfitBusiness business, PortalProfitSum sum) => sums[business] = sums.GetValueOrDefault(business, PortalProfitSum.Zero) + sum;

        // A business that is on is listed even when it sold nothing.
        var on = active.Values.Aggregate(BusinessArea.None, (all, a) => all | a);
        foreach (var area in new[] { BusinessArea.Store, BusinessArea.Carinderia, BusinessArea.FastFood, BusinessArea.Gadgets }.Where(a => (on & a) != 0))
        {
            Add(Of(area), PortalProfitSum.Zero);
        }

        PortalProfitBusiness For(PortalProfitLine l) => l.Sku == ServiceHandler.FeeSku ? PortalProfitBusiness.EWallet
            : Of(PortalBusinesses.One(l.Kind, active.GetValueOrDefault(l.BranchId),
                products.TryGetValue(l.ProductId, out var p) ? PortalBusinesses.AreasOf(p) : BusinessArea.Store));
        foreach (var l in lines)
        {
            Add(For(l), new PortalProfitSum(l.Net - l.Vat, 0, l.Cost, 0));
        }

        foreach (var l in bare)
        {
            Add(For(l), PortalProfitSum.Zero with { NoCost = l.BareNet });
        }

        foreach (var d in days.Where(d => d.ChannelCommission != 0))
        {
            Add(d.Kind switch { PortalSaleKind.FastFood => PortalProfitBusiness.FastFood, PortalSaleKind.Carinderia => PortalProfitBusiness.Carinderia, _ => PortalProfitBusiness.Store },
                PortalProfitSum.Zero with { ChannelCommission = d.ChannelCommission });
        }

        Add(PortalProfitBusiness.EWallet, PortalProfitSum.Zero with { ServiceCommission = days.Sum(d => d.ServiceCommission) });
        Add(PortalProfitBusiness.Unsorted, total - sums.Values.Aggregate(PortalProfitSum.Zero, (a, b) => a + b));

        return sums.Where(s => !s.Value.IsEmpty || (s.Key < PortalProfitBusiness.EWallet && (on & AreaOf(s.Key)) != 0))
            .Select(s => new PortalBusinessProfit(s.Key, s.Value))
            .OrderBy(b => b.Business == PortalProfitBusiness.Unsorted).ThenByDescending(b => b.Sum.Gross).ThenBy(b => b.Business).ToList();
    }

    private static PortalProfitBusiness Of(BusinessArea area) => area switch
    {
        BusinessArea.Carinderia => PortalProfitBusiness.Carinderia,
        BusinessArea.FastFood => PortalProfitBusiness.FastFood,
        BusinessArea.Gadgets => PortalProfitBusiness.Gadgets,
        _ => PortalProfitBusiness.Store,
    };

    private static BusinessArea AreaOf(PortalProfitBusiness business) => business switch
    {
        PortalProfitBusiness.Carinderia => BusinessArea.Carinderia,
        PortalProfitBusiness.FastFood => BusinessArea.FastFood,
        PortalProfitBusiness.Gadgets => BusinessArea.Gadgets,
        _ => BusinessArea.Store,
    };

    /// <summary>Every counter in use, also one that sold nothing, and any other that has figures in the period.</summary>
    private static List<PortalCounterProfit> Counters(IReadOnlyList<PortalProfitDay> days, List<PortalProfitLine> bare,
        Dictionary<Guid, PortalDevice> devices, IReadOnlyList<PortalStore> chosen)
    {
        var branches = chosen.ToDictionary(s => s.Id, s => s.Name);
        var sold = days.ToLookup(d => (d.DeviceId, d.BranchId));
        return sold.Select(g => g.Key)
            .Union(devices.Values.Where(d => !d.IsBlocked && branches.ContainsKey(d.StoreId)).Select(d => (DeviceId: d.Id, BranchId: d.StoreId)))
            .Select(k => new PortalCounterProfit(k.DeviceId, devices.GetValueOrDefault(k.DeviceId)?.Name ?? "Unknown counter",
                branches.GetValueOrDefault(k.BranchId) ?? "?", devices.GetValueOrDefault(k.DeviceId),
                Sum(sold[k]) with { NoCost = bare.Where(l => l.DeviceId == k.DeviceId && l.BranchId == k.BranchId).Sum(l => l.BareNet) }))
            .OrderByDescending(c => c.Sum.Gross).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static List<PortalNoCostItem> NoCostItems(List<PortalProfitLine> bare, Dictionary<Guid, PortalProductArea> products) =>
        bare.GroupBy(l => l.ProductId).Select(g =>
        {
            var reason = Reason(products.GetValueOrDefault(g.Key)?.Type)!.Value;
            var known = reason == NoCostReason.NeverReceived && g.All(l => l.AverageCost is not null);
            return new PortalNoCostItem(g.Key, g.First().Sku, g.First().Name, reason, g.Sum(l => l.BareQuantity), g.Sum(l => l.BareNet),
                known ? Math.Round(g.Sum(l => l.BareQuantity * l.AverageCost!.Value), 2, MidpointRounding.AwayFromZero) : null);
        }).Where(i => i.Sales > 0).OrderByDescending(i => i.Sales).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
}
