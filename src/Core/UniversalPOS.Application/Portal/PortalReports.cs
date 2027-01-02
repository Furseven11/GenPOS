using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Portal;

public enum PortalReportTab
{
    Money,
    Readings,
    Stock,
    Utang,
    Payables,
    EWallet,
    Expenses,
    Food,
    Transfers,
    Gadgets,
    Store,
    FastFood,
}

/// <summary>Gross profit as the device computes it: sales less VAT less cost, minus returns (total less VAT less cost).</summary>
public sealed record PortalProfit(decimal NetOfVat, decimal Cost, decimal GrossProfit, decimal Expenses, decimal AfterExpenses, decimal Commission,
    PortalMoneyTotals Totals)
{
    public static PortalProfit From(PortalMoneyTotals t)
    {
        var net = t.SalesTotal - t.SalesVat - (t.ReturnTotal - t.ReturnVat);
        var cost = t.SalesCost - t.ReturnCost;
        var gross = net - cost - t.ChannelCommission;
        return new PortalProfit(net, cost, gross, t.Expenses, gross - t.Expenses, t.ChannelCommission, t);
    }
}

/// <summary>A customer's or supplier's open balance, aged oldest-first (payments settle the oldest charges first).</summary>
public sealed record PortalBalance(Guid Id, string Code, string Name, decimal Balance, decimal CreditLimit, decimal NotDue, decimal Days1To30,
    decimal Days31To60, decimal Over60, DateTimeOffset? LastActivity);

public sealed record PortalReportsView(
    string BusinessName,
    IReadOnlyList<PortalStore> Stores,
    PortalStore? Store,
    PortalPeriod Period,
    TimeZoneInfo Zone,
    PortalReportTab Tab,
    PortalProfit? Profit,
    IReadOnlyList<PortalPaymentTotal> Payments,
    IReadOnlyList<PortalZRow> Readings,
    IReadOnlyList<PortalStockRow> Stock,
    IReadOnlyList<PortalBalance> Balances,
    IReadOnlyList<PortalServiceTotal> Services,
    IReadOnlyList<PortalExpenseTotal> Expenses,
    IReadOnlyList<PortalFoodTotal> Food,
    IReadOnlyList<PortalTransferRow> Transfers,
    PortalGadgetsView? Gadgets = null,
    PortalBusinessView? Business = null)
{
    /// <summary>Reports of services the business doesn't have and never used: the menu leaves them out.</summary>
    public IReadOnlySet<PortalReportTab> Hidden { get; init; } = new HashSet<PortalReportTab>();

    public static PortalReportTab Parse(string? value) =>
        Enum.TryParse<PortalReportTab>(value, ignoreCase: true, out var tab) && Enum.IsDefined(tab) ? tab : PortalReportTab.Money;
}

/// <summary>Owner portal report tabs (read-only). The tenant always comes from the signed-in portal user.</summary>
public sealed class PortalReportsHandler(IPortalQueries queries, IPortalReportQueries reports, IAccountStore accounts, IClock clock)
{
    public const int MaxReadings = 300;

    public async Task<PortalReportsView> GetAsync(PortalActor actor, Guid? storeId, PortalPeriodKind kind, PortalReportTab tab,
        CancellationToken cancellationToken = default, string? serial = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = await queries.StoresAsync(actor.TenantId, cancellationToken);
        var store = storeId is { } id ? stores.FirstOrDefault(s => s.Id == id) : null;
        var scope = store?.Id;
        var zone = PortalPeriod.Zone(store?.TimeZone ?? stores.FirstOrDefault()?.TimeZone);
        var now = clock.UtcNow;
        var period = PortalPeriod.For(kind, now, zone);
        var (fromDay, toDay) = Days(period, zone);
        var t = actor.TenantId;
        var ct = cancellationToken;

        PortalProfit? profit = null;
        IReadOnlyList<PortalPaymentTotal> payments = [];
        IReadOnlyList<PortalZRow> readings = [];
        IReadOnlyList<PortalStockRow> stock = [];
        IReadOnlyList<PortalBalance> balances = [];
        IReadOnlyList<PortalServiceTotal> services = [];
        IReadOnlyList<PortalExpenseTotal> expenses = [];
        IReadOnlyList<PortalFoodTotal> food = [];
        IReadOnlyList<PortalTransferRow> transfers = [];
        PortalGadgetsView? gadgets = null;
        switch (tab)
        {
            case PortalReportTab.Money:
                profit = PortalProfit.From(await reports.MoneyAsync(t, scope, period.From, period.To, fromDay, toDay, ct));
                payments = await reports.PaymentsAsync(t, scope, period.From, period.To, ct);
                break;
            case PortalReportTab.Readings:
                readings = await reports.ZReadingsAsync(t, scope, period.From, period.To, MaxReadings, ct);
                break;
            case PortalReportTab.Stock:
                stock = await reports.StockAsync(t, scope, ct);
                break;
            case PortalReportTab.Utang:
            case PortalReportTab.Payables:
                var (parties, lines) = await reports.LedgerAsync(t, tab == PortalReportTab.Utang ? "customer" : "supplier", scope, ct);
                balances = Age(parties, lines, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime));
                break;
            case PortalReportTab.EWallet:
                services = await reports.ServicesAsync(t, scope, period.From, period.To, ct);
                break;
            case PortalReportTab.Expenses:
                expenses = await reports.ExpensesAsync(t, scope, fromDay, toDay, ct);
                break;
            case PortalReportTab.Food:
            case PortalReportTab.FastFood:
                food = await reports.FoodAsync(t, scope, period.From, period.To, tab == PortalReportTab.FastFood, ct);
                break;
            case PortalReportTab.Transfers:
                transfers = PortalTransfers.Fold(await reports.TransfersAsync(t, scope, now - PortalTransfers.LookBack, ct), now);
                break;
            case PortalReportTab.Gadgets:
                gadgets = PortalGadgets.Fold(await reports.StoreEventsAsync(t, scope, now - PortalGadgets.LookBack, ct),
                    await reports.SalespeopleAsync(t, scope, period.From, period.To, ct),
                    await reports.SuspectSerialsAsync(t, PortalGadgets.MaxSuspects, ct), scope,
                    PortalGadgets.Code(serial) is { } code ? await reports.SerialAsync(t, code, ct) : null, now, zone);
                break;
        }

        var business = PortalBusinesses.Of(tab) is { } area
            ? await BusinessAsync(t, stores, scope, period, area, food.Where(f => f.Group == "Order type").Sum(f => f.Commission), now, ct)
            : null;

        return new PortalReportsView(await queries.BusinessNameAsync(t, ct) ?? "Your business", stores, store, period, zone, tab, profit, payments,
            readings, stock, balances, services, expenses, food, transfers, gadgets, business) { Hidden = await HiddenAsync(t, now, ct) };
    }

    private async Task<IReadOnlySet<PortalReportTab>> HiddenAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var account = await accounts.ForTenantAsync(tenantId, ct);
        var missing = Enum.GetValues<PortalReportTab>().Where(tab => PortalBusinesses.ModuleOf(tab) is { } m && account?.Bought(m, now) == false)
            .ToDictionary(tab => tab, tab => PortalBusinesses.ModuleOf(tab)!);
        if (missing.Count == 0)
        {
            return new HashSet<PortalReportTab>();
        }

        var used = await reports.ModulesWithRecordsAsync(tenantId, missing.Values, ct);
        return missing.Where(m => !used.Contains(m.Value)).Select(m => m.Key).ToHashSet();
    }

    private async Task<PortalBusinessView> BusinessAsync(Guid tenantId, IReadOnlyList<PortalStore> stores, Guid? scope, PortalPeriod period,
        BusinessArea area, decimal commission, DateTimeOffset now, CancellationToken ct)
    {
        var active = await PortalBusinesses.ActiveAsync(accounts, tenantId, stores, now, ct);
        var products = (await reports.ProductAreasAsync(tenantId, ct)).ToDictionary(p => p.Id, PortalBusinesses.AreasOf);
        var (sales, sold) = await reports.SoldAsync(tenantId, scope, period.From, period.To, PortalBusinesses.SoldBy(area, active, products), ct);
        var stock = (await reports.StockAsync(tenantId, scope, ct))
            .Where(s => products.GetValueOrDefault(s.ProductId, BusinessArea.Store) is var areas && active.GetValueOrDefault(s.StoreId) is var on
                && new AreaFilter(area, on).Includes(areas) && s.Service == ServiceRules.Place(area, areas, on))
            .ToList();
        return new PortalBusinessView(area, sales, sold.Sum(p => p.Net), sold.Sum(p => p.Vat), sold.Sum(p => p.Cost), commission, sold, stock);
    }

    /// <summary>Store-local first day and the day after the last day of a period.</summary>
    public static (DateOnly From, DateOnly ToExclusive) Days(PortalPeriod period, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(period);
        return (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(period.From, zone).DateTime),
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(period.To, zone).DateTime));
    }

    /// <summary>
    /// Open balances aged oldest-first: payments and credits (negative lines) settle the oldest charges first; what is left of
    /// each charge goes in a bucket by days past its due date (or its date when it has none). Only parties with a balance.
    /// </summary>
    public static IReadOnlyList<PortalBalance> Age(IReadOnlyList<PortalParty> parties, IReadOnlyList<PortalLedgerLine> lines, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(parties);
        ArgumentNullException.ThrowIfNull(lines);
        var result = new List<PortalBalance>();
        foreach (var group in lines.GroupBy(l => l.PartyId))
        {
            var ordered = group.OrderBy(l => l.OccurredAt).ToList();
            var balance = ordered.Sum(l => l.Amount);
            if (balance == 0)
            {
                continue;
            }

            var credit = -ordered.Where(l => l.Amount < 0).Sum(l => l.Amount);
            decimal notDue = 0, d30 = 0, d60 = 0, over = 0;
            foreach (var charge in ordered.Where(l => l.Amount > 0))
            {
                var open = charge.Amount;
                var used = Math.Min(open, credit);
                open -= used;
                credit -= used;
                if (open <= 0)
                {
                    continue;
                }

                var due = charge.DueDate ?? DateOnly.FromDateTime(charge.OccurredAt.UtcDateTime);
                var late = today.DayNumber - due.DayNumber;
                if (late <= 0)
                {
                    notDue += open;
                }
                else if (late <= 30)
                {
                    d30 += open;
                }
                else if (late <= 60)
                {
                    d60 += open;
                }
                else
                {
                    over += open;
                }
            }

            var party = parties.FirstOrDefault(p => p.Id == group.Key);
            result.Add(new PortalBalance(group.Key, party?.Code ?? "?", party?.Name ?? "(not uploaded yet)", balance, party?.CreditLimit ?? 0,
                balance < 0 ? balance : notDue, d30, d60, over, ordered[^1].OccurredAt));
        }

        return result.OrderByDescending(b => b.Over60).ThenByDescending(b => b.Balance).ToList();
    }
}

/// <summary>One store-local day of the monthly file (BIR sales summary columns, like the device's monthly export).</summary>
public sealed record PortalMonthDay(DateOnly Day, string StoreName, int SalesCount, decimal Gross, decimal RegularDiscounts, decimal SpecialDiscounts,
    decimal VatExemptions, decimal VatableSales, decimal Vat, decimal VatExemptSales, decimal ZeroRatedSales, decimal Total, int VoidCount,
    decimal VoidAmount, decimal Returns, decimal Net);

/// <summary>Monthly sales file for the accountant: one row per store and local day, every day of the month (zero days too).</summary>
public sealed class PortalMonthlyExportHandler(IPortalQueries queries, IPortalReportQueries reports)
{
    public static readonly string[] Columns =
    [
        "Day", "Branch", "Sales", "Gross", "Regular discounts", "Special discounts", "VAT exemptions", "Vatable sales", "VAT", "VAT-exempt sales",
        "Zero-rated sales", "Total", "Voids", "Void amount", "Returns", "Net",
    ];

    public async Task<IReadOnlyList<PortalMonthDay>> DaysAsync(PortalActor actor, Guid? storeId, int year, int month,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = await queries.StoresAsync(actor.TenantId, cancellationToken);
        var chosen = storeId is { } id ? stores.Where(s => s.Id == id).ToList() : stores.ToList();
        if (chosen.Count == 0)
        {
            return [];
        }

        var first = new DateOnly(year, month, 1);
        var next = first.AddMonths(1);
        // Widen the UTC window by a day each side so every store's local month is covered whatever its zone; rows are then
        // placed by their own store's local date.
        var from = PortalPeriod.ToUtc(first, TimeZoneInfo.Utc).AddDays(-1);
        var to = PortalPeriod.ToUtc(next, TimeZoneInfo.Utc).AddDays(1);
        var (sales, returns) = await reports.MonthFactsAsync(actor.TenantId, storeId is null ? null : chosen[0].Id, from, to, cancellationToken);

        var rows = new List<PortalMonthDay>();
        foreach (var store in chosen.OrderBy(s => s.Name))
        {
            var zone = PortalPeriod.Zone(store.TimeZone);
            DateOnly Local(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
            var storeSales = sales.Where(s => s.StoreId == store.Id).GroupBy(s => Local(s.OccurredAt)).ToDictionary(g => g.Key, g => g.ToList());
            var storeReturns = returns.Where(r => r.StoreId == store.Id).GroupBy(r => Local(r.OccurredAt))
                .ToDictionary(g => g.Key, g => g.Sum(r => r.Total));
            for (var day = first; day < next; day = day.AddDays(1))
            {
                var list = storeSales.GetValueOrDefault(day) ?? [];
                var done = list.Where(s => !s.Voided).ToList();
                var voided = list.Where(s => s.Voided).ToList();
                var total = done.Sum(s => s.Total);
                var back = storeReturns.GetValueOrDefault(day);
                rows.Add(new PortalMonthDay(day, store.Name, done.Count, done.Sum(s => s.Gross), done.Sum(s => s.Discounts - s.SpecialDiscounts),
                    done.Sum(s => s.SpecialDiscounts), done.Sum(s => s.VatExemptions), done.Sum(s => s.VatableSales), done.Sum(s => s.Vat),
                    done.Sum(s => s.VatExemptSales), done.Sum(s => s.ZeroRatedSales), total, voided.Count, voided.Sum(s => s.Total), back, total - back));
            }
        }

        return rows;
    }

    /// <summary>CSV (UTF-8 with BOM so Excel shows ₱ and ñ). Text cells that could start a formula get a leading apostrophe.</summary>
    public static byte[] ToCsv(IReadOnlyList<PortalMonthDay> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', Columns.Select(Cell)));
        foreach (var r in rows)
        {
            string N(decimal v) => v.ToString("0.00", inv);
            sb.AppendLine(string.Join(',', r.Day.ToString("yyyy-MM-dd", inv), Cell(r.StoreName), r.SalesCount.ToString(inv), N(r.Gross),
                N(r.RegularDiscounts), N(r.SpecialDiscounts), N(r.VatExemptions), N(r.VatableSales), N(r.Vat), N(r.VatExemptSales),
                N(r.ZeroRatedSales), N(r.Total), r.VoidCount.ToString(inv), N(r.VoidAmount), N(r.Returns), N(r.Net)));
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    public static string Cell(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0 && "=+-@\t\r".Contains(text[0], StringComparison.Ordinal))
        {
            text = "'" + text;
        }

        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }
}
