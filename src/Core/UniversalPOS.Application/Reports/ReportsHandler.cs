using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Expenses;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Reports;

/// <summary>
/// The owner's dashboard and the on-device reports. Profit and cost need reports.profit (Owner and Admin by default);
/// everything else reports.view. Totals come straight from the records (sales, sale-line cost snapshots, ledgers, expenses).
/// </summary>
public sealed class ReportsHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    IReportQueries queries,
    ICashRepository cash,
    CashSupport support,
    ExpenseHandler expenses,
    CustomerHandler customers,
    SupplierHandler suppliers,
    EServices.ServiceHandler eservices,
    FoodReports food,
    GadgetReports gadgets,
    Catalog.BusinessAreas areas,
    IClock clock)
{
    public const int TopCount = 10;
    public const int SlowMoverDays = 30;

    public static IReadOnlyList<ReportOption> Options { get; } =
    [
        new(ReportKind.SalesByDay, "Sales", "Sales by day", false, true),
        new(ReportKind.SalesByProduct, "Sales", "Sales by product", false, true),
        new(ReportKind.SalesByCategory, "Sales", "Sales by category", false, true),
        new(ReportKind.SalesByCashier, "Sales", "Sales by cashier", false, true),
        new(ReportKind.SalesByPaymentMethod, "Sales", "Sales by payment method", false, true),
        new(ReportKind.VoidsAndReturns, "Sales", "Voids and returns", false, true),
        new(ReportKind.ProfitByDay, "Profit", "Profit by day", true, true),
        new(ReportKind.ProfitByProduct, "Profit", "Profit by product", true, true),
        new(ReportKind.ProfitByCategory, "Profit", "Profit by category", true, true),
        new(ReportKind.InventoryValue, "Stock", "Inventory value", false, true),
        new(ReportKind.StockOnHand, "Stock", "Stock on hand and value", false, false),
        new(ReportKind.LowStock, "Stock", "Low and out of stock", false, false),
        new(ReportKind.SlowMovers, "Stock", $"Slow movers (no sale in {SlowMoverDays} days)", false, false),
        new(ReportKind.StockMovements, "Stock", "Stock movements", false, true),
        new(ReportKind.CashShifts, "Cash", "Shifts, over/short and cash moves", false, true),
        new(ReportKind.CustomerBalances, "Customers", "Customer balances (utang)", false, false),
        new(ReportKind.SupplierBalances, "Suppliers", "What we owe suppliers", false, false),
        new(ReportKind.PurchasesBySupplier, "Suppliers", "Purchases by supplier", false, true),
        new(ReportKind.PurchasesByProduct, "Suppliers", "Purchases by product", false, true),
        new(ReportKind.ExpensesByCategory, "Expenses", "Expenses by category", false, true),
        new(ReportKind.ExpenseList, "Expenses", "Expense list", false, true),
        new(ReportKind.ServicesIncome, "Services", "Services income (fees and commissions)", false, true),
        new(ReportKind.ServicesList, "Services", "Services list (e-wallet, load, bills)", false, true),
        new(ReportKind.ServiceWallets, "Services", "Wallet balances", false, false),
        new(ReportKind.FoodByOrderType, FoodGroup, "Sales by order type (dine-in, take-out, delivery)", false, true),
        new(ReportKind.FoodByChannel, FoodGroup, "Delivery channels and commissions", false, true),
        new(ReportKind.FoodByServer, FoodGroup, "Sales by server", false, true),
        new(ReportKind.FoodByHour, FoodGroup, "Sales by hour, average bill and guests", false, true),
        new(ReportKind.FoodDishes, FoodGroup, "Best and slowest dishes", false, true),
        new(ReportKind.FoodServiceCharge, FoodGroup, "Service charge to distribute", false, true),
        new(ReportKind.FoodKitchenCancels, FoodGroup, "Kitchen cancels", false, true),
        new(ReportKind.FoodSoldOut, FoodGroup, "Sold-out times", false, true),
        new(ReportKind.FastLateOrders, FoodGroup, "Fast food: late orders", false, true),
        new(ReportKind.FastSizes, FoodGroup, "Fast food: best sellers by size", false, true),
        new(ReportKind.FastMeals, FoodGroup, "Fast food: meals sold", false, true),
        new(ReportKind.IngredientsUsed, FoodGroup, "Ingredients used by recipes", false, true),
        new(ReportKind.FoodCost, FoodGroup, "Food cost by item (recipes)", true, false),
        new(ReportKind.SalesBySalesperson, GadgetGroup, "Sales by salesperson", false, true),
        new(ReportKind.OpenClaims, GadgetGroup, "Open claims and repairs", false, false),
        new(ReportKind.UnitsAtSuppliers, GadgetGroup, "Units at suppliers", false, false),
        new(ReportKind.UnclaimedItems, GadgetGroup, "Not picked up yet", false, false),
        new(ReportKind.SerialsNotMatching, GadgetGroup, "Serial numbers that don't match stock", false, false),
        new(ReportKind.LendersOwe, GadgetGroup, "What lenders owe (installments)", false, false),
    ];

    /// <summary>The group of the food service reports (shown when food service is on).</summary>
    public const string FoodGroup = "Food";

    /// <summary>The group of the Computers and gadgets reports (shown when the module is on).</summary>
    public const string GadgetGroup = "Computers and gadgets";

    /// <summary>The store-local days of a period preset (custom uses the given days).</summary>
    public async Task<(DateOnly From, DateOnly To)> ResolveAsync(ReportPeriod period, DateOnly? from = null, DateOnly? to = null,
        CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var today = StoreTime.Day(clock.UtcNow, await support.ZoneAsync(actor, cancellationToken));
        return period switch
        {
            ReportPeriod.Today => (today, today),
            ReportPeriod.Yesterday => (today.AddDays(-1), today.AddDays(-1)),
            ReportPeriod.Last7Days => (today.AddDays(-6), today),
            ReportPeriod.Last30Days => (today.AddDays(-29), today),
            ReportPeriod.ThisMonth => (new DateOnly(today.Year, today.Month, 1), today),
            _ => (from ?? today, to ?? today),
        };
    }

    /// <summary>Whether the signed-in user sees cost and profit (the screens hide those reports otherwise).</summary>
    public async Task<bool> CanSeeProfitAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.ReportsProfit);
    }

    public async Task<DashboardView> DashboardAsync(DateOnly from, DateOnly to, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ReportsView, approvalId, cancellationToken);
        var profit = actor.ApprovedBy is null
            ? (await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.ReportsProfit)
            : (await permissionResolver.ResolveAsync(actor.ApprovedBy.Value, actor.BranchId, cancellationToken)).Has(Permissions.ReportsProfit);
        var (zone, f, t) = await BoundsAsync(actor, from, to, cancellationToken);
        var s = await queries.SalesAsync(actor.BranchId, f, t, cancellationToken);
        var net = NetSales(s);
        var cogs = s.Cost - s.ReturnCost;
        var exp = await expenses.ListCoreAsync(actor, from, to, cancellationToken);
        var stock = await queries.StockAsync(actor.TenantId, actor.BranchId, false, cancellationToken);
        var receivables = await customers.SummaryAsync(TopCount, cancellationToken);
        var payables = await suppliers.SummaryAsync(cancellationToken);
        var products = await queries.SalesByProductAsync(actor.BranchId, f, t, cancellationToken);
        var hours = await queries.SalesByHourAsync(actor.BranchId, f, t, cancellationToken);
        var days = Days(hours, zone, from, to).Select(d => new DayPoint(d.Day, d.Total - d.Vat, profit ? d.Total - d.Vat - d.Cost : null)).ToList();
        return new DashboardView(from, to, s.Sales, net, s.Total - s.ReturnTotal,
            profit ? cogs : null,
            profit ? net - cogs : null,
            profit && net != 0 ? decimal.Round((net - cogs) / net * 100m, 1) : null,
            exp.Total,
            profit ? net - cogs - exp.Total : null,
            profit ? stock.Sum(x => x.Value) : null,
            receivables.TotalOwed,
            payables.TotalOwed,
            payables.Overdue,
            stock.Count(IsLow),
            stock.Count(x => x.OnHand <= 0),
            products.OrderByDescending(p => p.Net).Take(TopCount)
                .Select(p => new TopProduct(p.Detail ?? string.Empty, p.Name, p.Quantity, p.Net, profit ? p.Net - p.Vat - p.Cost : null)).ToList(),
            receivables.TopDebtors,
            await queries.SalesByMethodAsync(actor.BranchId, f, t, cancellationToken),
            exp.ByCategory.Take(TopCount).ToList(),
            days,
            profit);
    }

    /// <summary>The reports of E-wallet and bills, which has no products.</summary>
    public static IReadOnlyList<ReportOption> EServiceOptions { get; } =
        [.. Options.Where(o => o.Kind is ReportKind.ServicesIncome or ReportKind.ServicesList or ReportKind.ServiceWallets)];

    /// <summary>The reports of one business, in the order its screen shows them (docs/SPRINT-15.md).</summary>
    public static IReadOnlyList<ReportOption> OptionsFor(BusinessArea area)
    {
        ReportKind[] goods =
        [
            ReportKind.SalesByProduct, ReportKind.SalesByCategory, ReportKind.ProfitByProduct, ReportKind.ProfitByCategory, ReportKind.InventoryValue,
            ReportKind.StockOnHand,
            ReportKind.LowStock, ReportKind.SlowMovers, ReportKind.StockMovements, ReportKind.PurchasesBySupplier, ReportKind.PurchasesByProduct,
        ];
        ReportKind[] own = area switch
        {
            BusinessArea.Carinderia =>
            [
                ReportKind.FoodDishes, ReportKind.FoodByOrderType, ReportKind.FoodByChannel, ReportKind.FoodByServer, ReportKind.FoodByHour,
                ReportKind.FoodServiceCharge, ReportKind.FoodKitchenCancels, ReportKind.FoodSoldOut, ReportKind.IngredientsUsed, ReportKind.FoodCost,
            ],
            BusinessArea.FastFood =>
            [
                ReportKind.FastSizes, ReportKind.FastMeals, ReportKind.FastLateOrders, ReportKind.FoodByOrderType, ReportKind.FoodByHour,
                ReportKind.FoodSoldOut, ReportKind.IngredientsUsed, ReportKind.FoodCost,
            ],
            BusinessArea.Gadgets => [.. Options.Where(o => o.Group == GadgetGroup).Select(o => o.Kind)],
            _ => [],
        };
        ReportKind[] order = area == BusinessArea.Store ? goods : [.. own, .. goods];
        return order.Select(k => Options.First(o => o.Kind == k)).ToList();
    }

    /// <param name="area">Only one business; takes a report of <see cref="OptionsFor"/>.</param>
    public async Task<ReportTable> RunAsync(ReportKind kind, DateOnly from, DateOnly to, Guid? approvalId = null, CancellationToken cancellationToken = default,
        BusinessArea? area = null)
    {
        var option = (area is { } only ? OptionsFor(only) : Options).FirstOrDefault(o => o.Kind == kind) ?? throw new ValidationException("Unknown report.");
        var actor = await authorization.EnsureAsync(option.NeedsProfit ? Permissions.ReportsProfit : Permissions.ReportsView, approvalId, cancellationToken);
        var (zone, f, t) = await BoundsAsync(actor, from, to, cancellationToken);
        var costs = (await permissionResolver.ResolveAsync(actor.ApprovedBy ?? actor.UserId, actor.BranchId, cancellationToken))
            .Has(Permissions.InventoryCostsView);
        var filter = await areas.FilterAsync(actor.TenantId, area, cancellationToken);
        var title = area is { } named ? $"{Catalog.BusinessAreas.Title(named)}: {option.Title}" : option.Title;
        ReportTable Table(IReadOnlyList<string> cols, IEnumerable<IReadOnlyList<string>> rows, IReadOnlyList<string>? totals = null, string? note = null) =>
            new(title, from, to, cols, rows.ToList(), totals, note);

        if (FoodReports.IsFood(kind))
        {
            var ft = await food.RunAsync(kind, actor, zone, f, t, costs, filter, cancellationToken);
            return Table(ft.Columns, ft.Rows, ft.Totals, ft.Note);
        }

        if (GadgetReports.IsGadget(kind))
        {
            var gt = await gadgets.RunAsync(kind, actor, f, t, cancellationToken);
            return Table(gt.Columns, gt.Rows, gt.Totals, gt.Note);
        }

        switch (kind)
        {
            case ReportKind.InventoryValue:
            {
                var report = await InventoryAsync(actor, f, t, filter, cancellationToken);
                IReadOnlyList<string> Money(params string[] cells) => costs ? cells : [];
                return Table([.. InventoryValue.Columns, .. Money("Cost per unit", "Value")],
                    report.Rows.Select(r => (IReadOnlyList<string>)[r.Name, r.Sku, r.Unit ?? string.Empty, r.IsOut ? "Out of stock" : string.Empty, Q(r.Beginning), Q(r.Added),
                        Q(r.Sold), Q(r.OutReturn), Q(r.Ending), r.Actual is { } a ? Q(a) : string.Empty, r.Variance is { } v ? Q(v) : string.Empty,
                        .. Money(r.Cost is { } c ? M(c) : "No cost", M(r.Value))]),
                    costs ? [$"{report.Rows.Count} items", .. Enumerable.Repeat(string.Empty, InventoryValue.Columns.Count), M(report.Value)] : null,
                    InventoryValue.Note + (costs ? string.Empty : " Costs are hidden: they need the \"see product costs\" permission."));
            }

            case ReportKind.SalesByDay:
            case ReportKind.ProfitByDay:
            {
                var days = Days(await queries.SalesByHourAsync(actor.BranchId, f, t, cancellationToken), zone, from, to).Where(d => d.Sales > 0).ToList();
                if (kind == ReportKind.SalesByDay)
                {
                    return Table(["Day", "Sales", "Gross", "Discounts", "Total paid", "VAT", "Vatable", "VAT-exempt", "Zero-rated"],
                        days.Select(d => Row(Day(d.Day), Count(d.Sales), M(d.Gross), M(d.RegularDiscounts + d.SpecialDiscounts), M(d.Total), M(d.Vat),
                            M(d.VatableSales), M(d.VatExemptSales), M(d.ZeroRatedSales))),
                        Row("Total", Count(days.Sum(d => d.Sales)), M(days.Sum(d => d.Gross)), M(days.Sum(d => d.RegularDiscounts + d.SpecialDiscounts)),
                            M(days.Sum(d => d.Total)), M(days.Sum(d => d.Vat)), M(days.Sum(d => d.VatableSales)), M(days.Sum(d => d.VatExemptSales)),
                            M(days.Sum(d => d.ZeroRatedSales))),
                        "Completed sales; voided sales are not counted. Returns are in Voids and returns.");
                }

                return Table(["Day", "Sales", "Net sales (no VAT)", "Cost", "Gross profit", "Margin %"],
                    days.Select(d => Row(Day(d.Day), Count(d.Sales), M(d.Total - d.Vat), M(d.Cost), M(d.Total - d.Vat - d.Cost), Pct(d.Total - d.Vat - d.Cost, d.Total - d.Vat))),
                    Row("Total", Count(days.Sum(d => d.Sales)), M(days.Sum(d => d.Total - d.Vat)), M(days.Sum(d => d.Cost)),
                        M(days.Sum(d => d.Total - d.Vat - d.Cost)), Pct(days.Sum(d => d.Total - d.Vat - d.Cost), days.Sum(d => d.Total - d.Vat))),
                    "Cost is the average cost recorded on each sale line. Returns are not deducted per day; see the dashboard for the period total.");
            }

            case ReportKind.SalesByProduct:
            case ReportKind.SalesByCategory:
            case ReportKind.SalesByCashier:
            case ReportKind.ProfitByProduct:
            case ReportKind.ProfitByCategory:
            {
                var rows = kind switch
                {
                    ReportKind.SalesByProduct or ReportKind.ProfitByProduct => await queries.SalesByProductAsync(actor.BranchId, f, t, cancellationToken, filter),
                    ReportKind.SalesByCategory or ReportKind.ProfitByCategory => await queries.SalesByCategoryAsync(actor.BranchId, f, t, cancellationToken, filter),
                    _ => await queries.SalesByCashierAsync(actor.BranchId, f, t, cancellationToken),
                };
                var name = kind switch
                {
                    ReportKind.SalesByProduct or ReportKind.ProfitByProduct => "Product",
                    ReportKind.SalesByCategory or ReportKind.ProfitByCategory => "Category",
                    _ => "Cashier",
                };
                rows = rows.OrderByDescending(r => r.Net).ToList();
                if (kind is ReportKind.ProfitByProduct or ReportKind.ProfitByCategory)
                {
                    return Table([name, "Quantity", "Net sales (no VAT)", "Cost", "Gross profit", "Margin %"],
                        rows.Select(r => Row(Label(r), Q(r.Quantity), M(r.Net - r.Vat), M(r.Cost), M(r.Net - r.Vat - r.Cost), Pct(r.Net - r.Vat - r.Cost, r.Net - r.Vat))),
                        Row("Total", string.Empty, M(rows.Sum(r => r.Net - r.Vat)), M(rows.Sum(r => r.Cost)), M(rows.Sum(r => r.Net - r.Vat - r.Cost)),
                            Pct(rows.Sum(r => r.Net - r.Vat - r.Cost), rows.Sum(r => r.Net - r.Vat))),
                        "Returns are deducted. Quantities are in each product's base unit.");
                }

                return Table([name, "Quantity", "Sales", "Amount (VAT incl.)"],
                    rows.Select(r => Row(Label(r), kind == ReportKind.SalesByCashier ? string.Empty : Q(r.Quantity), Count(r.Sales), M(r.Net))),
                    Row("Total", string.Empty, string.Empty, M(rows.Sum(r => r.Net))),
                    "Returns are deducted. Line amounts are after discounts.");
            }

            case ReportKind.SalesByPaymentMethod:
            {
                var rows = await queries.SalesByMethodAsync(actor.BranchId, f, t, cancellationToken);
                return Table(["Method", "Payments", "Amount"], rows.Select(r => Row(r.Name, Count(r.Payments), M(r.Amount))),
                    Row("Total", Count(rows.Sum(r => r.Payments)), M(rows.Sum(r => r.Amount))),
                    "Money received on completed sales (change taken off). Charge to account is utang, not cash.");
            }

            case ReportKind.VoidsAndReturns:
            {
                var voids = await queries.VoidsAsync(actor.BranchId, f, t, cancellationToken);
                var returns = await queries.ReturnsAsync(actor.BranchId, f, t, cancellationToken);
                var rows = voids.Select(v => (v.OccurredAt, Row(Local(v.OccurredAt, zone), "Void", v.SeriesNumber ?? v.Number, v.SaleSeriesNumber ?? v.SaleNumber,
                        M(v.Total), string.Empty, v.Reason, v.UserName)))
                    .Concat(returns.Select(r => (r.OccurredAt, Row(Local(r.OccurredAt, zone), "Return", r.SeriesNumber ?? r.Number,
                        r.OriginalSeriesNumber ?? r.SaleNumber, M(r.Total), r.RefundMethod, r.Reason, r.UserName))))
                    .OrderBy(x => x.OccurredAt).Select(x => x.Item2);
                return Table(["Time", "Type", "Number", "Sale", "Amount", "Refund", "Reason", "By"], rows,
                    Row("Total", string.Empty, string.Empty, string.Empty, M(voids.Sum(v => v.Total) + returns.Sum(r => r.Total)), string.Empty, string.Empty,
                        string.Empty));
            }

            case ReportKind.StockOnHand:
            case ReportKind.LowStock:
            case ReportKind.SlowMovers:
            {
                var stock = await queries.StockAsync(actor.TenantId, actor.BranchId, kind != ReportKind.LowStock, cancellationToken, filter);
                var cutoff = clock.UtcNow.AddDays(-SlowMoverDays);
                var rows = kind switch
                {
                    ReportKind.LowStock => stock.Where(x => IsLow(x) || x.OnHand <= 0).OrderBy(x => x.OnHand > 0).ThenBy(x => x.Name).ToList(),
                    ReportKind.SlowMovers => stock.Where(x => x.OnHand > 0 && (x.LastSoldAt is null || x.LastSoldAt < cutoff))
                        .OrderByDescending(x => x.Value).ToList(),
                    _ => stock.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                };
                var cols = new List<string> { "SKU", "Product", "Category", "On hand", "Unit", "Reorder at", "Last sold" };
                if (costs)
                {
                    cols.AddRange(["Avg cost", "Value at cost"]);
                }

                return Table(cols, rows.Select(x =>
                    {
                        var r = new List<string> { x.Sku, x.Name, x.Category ?? string.Empty, Q(x.OnHand), x.BaseUnit, Q(x.ReorderLevel),
                            x.LastSoldAt is { } d ? Day(StoreTime.Day(d, zone)) : "never" };
                        if (costs)
                        {
                            r.AddRange([M(x.AverageCost), M(x.Value)]);
                        }

                        return (IReadOnlyList<string>)r;
                    }),
                    costs ? [$"{rows.Count} items", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, M(rows.Sum(x => x.Value))] : null,
                    costs ? null : "Costs are hidden: they need the \"see product costs\" permission.");
            }

            case ReportKind.StockMovements:
            {
                var rows = await queries.MovementsAsync(actor.BranchId, f, t, cancellationToken, filter);
                var cols = new List<string> { "SKU", "Product", "Type", "Reason", "Quantity", "Times" };
                if (costs)
                {
                    cols.Add("Cost");
                }

                return Table(cols, rows.OrderBy(r => r.Name).ThenBy(r => r.Type).Select(r =>
                {
                    var row = new List<string> { r.Sku, r.Name, r.Type, r.Reason ?? string.Empty, Q(r.Quantity), Count(r.Count) };
                    if (costs)
                    {
                        row.Add(M(r.Cost));
                    }

                    return (IReadOnlyList<string>)row;
                }), note: "Quantities in base units; out is negative.");
            }

            case ReportKind.CashShifts:
            {
                var shifts = await cash.ListAsync(actor.DeviceId, f, t, cancellationToken);
                var moves = shifts.Count == 0 ? [] : await cash.ListMovementsAsync(shifts.Select(x => x.Id).ToList(), cancellationToken);
                var names = await support.NamesAsync(shifts.Select(x => x.OpenedBy), cancellationToken);
                var rows = shifts.OrderBy(x => x.OpenedAt).Select(x =>
                {
                    var mine = moves.Where(m => m.SessionId == x.Id).ToList();
                    return Row(Count((int)x.Number), names[x.OpenedBy], Local(x.OpenedAt, zone), x.ClosedAt is { } c ? Local(c, zone) : "open",
                        M(x.StartingFund.Amount), M(mine.Where(m => m.Kind == CashMovementKind.CashIn).Sum(m => m.Amount.Amount)),
                        M(-mine.Where(m => m.Kind == CashMovementKind.CashOut).Sum(m => m.Amount.Amount)),
                        Count(mine.Count(m => m.Kind == CashMovementKind.NoSale)),
                        x.Status == CashSessionStatus.Closed ? M(x.ExpectedCash.Amount) : string.Empty,
                        x.Status == CashSessionStatus.Closed ? M(x.CountedCash.Amount) : string.Empty,
                        x.Status == CashSessionStatus.Closed ? M(x.OverShort.Amount) : string.Empty, x.OverShortReason ?? string.Empty);
                }).ToList();
                return Table(["Shift", "Opened by", "Opened", "Closed", "Starting cash", "Cash in", "Cash out", "No-sale opens", "Expected", "Counted",
                        "Over/short", "Reason"], rows,
                    Row("Total", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
                        M(shifts.Where(x => x.Status == CashSessionStatus.Closed).Sum(x => x.OverShort.Amount)), string.Empty),
                    "Shifts of this counter.");
            }

            case ReportKind.CustomerBalances:
            {
                var list = await customers.ListAsync(null, owingOnly: true, includeInactive: true, cancellationToken);
                return Table(["Code", "Customer", "Phone", "Balance", "Credit limit", "Last payment"],
                    list.Select(c => Row(c.Code, c.Name, c.Phone ?? string.Empty, M(c.Balance), M(c.CreditLimit),
                        c.LastPaymentAt is { } p ? Day(StoreTime.Day(p, zone)) : string.Empty)),
                    Row("Total", $"{list.Count} customers", string.Empty, M(list.Sum(c => c.Balance)), string.Empty, string.Empty));
            }

            case ReportKind.SupplierBalances:
            {
                var list = await suppliers.ListAsync(null, owingOnly: true, includeInactive: true, cancellationToken);
                return Table(["Code", "Supplier", "Terms", "Balance", "Overdue", "Due in 7 days"],
                    list.Select(x => Row(x.Code, x.Name, x.TermsDays is { } d ? $"{d} days" : "on delivery", M(x.Balance), M(x.Overdue), M(x.DueSoon))),
                    Row("Total", $"{list.Count} suppliers", string.Empty, M(list.Sum(x => x.Balance)), M(list.Sum(x => x.Overdue)), M(list.Sum(x => x.DueSoon))));
            }

            case ReportKind.PurchasesBySupplier:
            case ReportKind.PurchasesByProduct:
            {
                var byProduct = kind == ReportKind.PurchasesByProduct;
                var rows = await queries.PurchasesAsync(actor.BranchId, f, t, byProduct, cancellationToken, filter);
                return byProduct
                    ? Table(["Product", "Supplier", "Quantity", "Deliveries", "Cost"],
                        rows.OrderBy(r => r.Product).Select(r => Row(r.Product ?? string.Empty, r.Supplier, Q(r.Quantity), Count(r.Deliveries), M(r.Cost))),
                        Row("Total", string.Empty, string.Empty, string.Empty, M(rows.Sum(r => r.Cost))), "Quantities in base units.")
                    : Table(["Supplier", "Deliveries", "Cost"], rows.OrderByDescending(r => r.Cost).Select(r => Row(r.Supplier, Count(r.Deliveries), M(r.Cost))),
                        Row("Total", Count(rows.Sum(r => r.Deliveries)), M(rows.Sum(r => r.Cost))), "Posted deliveries; reversed ones are taken off.");
            }

            case ReportKind.ExpensesByCategory:
            case ReportKind.ExpenseList:
            {
                var list = await expenses.ListCoreAsync(actor, from, to, cancellationToken);
                if (kind == ReportKind.ExpensesByCategory)
                {
                    return Table(["Category", "Expenses", "Amount"], list.ByCategory.Select(c => Row(c.Name, Count(c.Count), M(c.Amount))),
                        Row("Total", Count(list.ByCategory.Sum(c => c.Count)), M(list.Total)));
                }

                return Table(["Day", "Number", "Category", "Description", "Paid with", "Reference", "Amount", "Status"],
                    list.Rows.OrderBy(r => r.SpentOn).Select(r => Row(Day(r.SpentOn), r.Number, r.CategoryName, r.Description, r.PaidWith, r.Reference ?? string.Empty,
                        M(r.Amount), r.Status == ExpenseStatus.Voided ? $"Voided: {r.VoidReason}" : "Recorded"))
                        .Concat(list.Uncategorised.Select(u => Row(Day(DateOnly.FromDateTime(u.LocalTime.DateTime)), u.SlipNumber, "Uncategorised", u.Note ?? string.Empty,
                            "Cash from drawer", string.Empty, M(u.Amount), "Needs a category"))),
                    Row("Total", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, M(list.Total), string.Empty),
                    "Voided expenses are listed but not counted.");
            }

            case ReportKind.ServicesIncome:
            case ReportKind.ServicesList:
            {
                var list = await eservices.ListCoreAsync(actor, from, to, null, cancellationToken);
                if (kind == ReportKind.ServicesIncome)
                {
                    return Table(["Service", "Provider", "Count", "Amount", "Fees", "Commissions", "Income"],
                        list.ByProvider.Select(p => Row(Domain.EServices.ServiceSettings.KindName(p.Kind), p.ProviderName, Count(p.Count), M(p.Amount),
                            M(p.Fees), M(p.Commissions), M(p.Fees + p.Commissions))),
                        Row("Total", string.Empty, Count(list.Count), M(list.Amount), M(list.Fees), M(list.Commissions), M(list.Income)),
                        "Amounts are customers' money passing through, not sales. Fees are also in sales (Service fee item).");
                }

                return Table(["Date", "Number", "Service", "Provider", "Number/account", "Reference", "Amount", "Fee", "Commission", "Cashier", "Status"],
                    list.Rows.OrderBy(r => r.LocalTime).Select(r => Row(r.LocalTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), r.Number,
                        r.KindName, r.ProviderName, r.MaskedAccount, r.Reference ?? string.Empty, M(r.Amount), M(r.Fee), M(r.Commission), r.UserName,
                        r.Status == Domain.EServices.ServiceTransactionStatus.Voided ? $"Voided: {r.VoidReason}" : "Done")),
                    Row("Total", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, M(list.Amount), M(list.Fees), M(list.Commissions),
                        string.Empty, string.Empty),
                    "Voided services are listed but not counted.");
            }

            case ReportKind.ServiceWallets:
            {
                var rows = await eservices.WalletRowsAsync(actor, cancellationToken);
                return Table(["Wallet", "Balance", "Low below", "Status"],
                    rows.Select(w => Row(w.Name, M(w.Balance), M(w.LowBalance), !w.Active ? "Hidden" : w.IsLow ? "LOW" : "OK")),
                    Row("Total", M(rows.Sum(w => w.Balance)), string.Empty, string.Empty));
            }

            default:
                throw new ValidationException("Unknown report.");
        }
    }

    /// <summary>The Inventory value report for its own screen (docs/SPRINT-52.md). Cost and value are empty for somebody who may not see costs.</summary>
    public async Task<InventoryValueView> InventoryValueAsync(DateOnly from, DateOnly to, BusinessArea? area = null, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ReportsView, approvalId, cancellationToken);
        var (_, f, t) = await BoundsAsync(actor, from, to, cancellationToken);
        var costs = (await permissionResolver.ResolveAsync(actor.ApprovedBy ?? actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.InventoryCostsView);
        var report = await InventoryAsync(actor, f, t, await areas.FilterAsync(actor.TenantId, area, cancellationToken), cancellationToken);
        return new InventoryValueView(from, to, costs, costs ? report : new InventoryValueReport([.. report.Rows.Select(r => r with { Cost = null, Value = 0 })]));
    }

    private async Task<InventoryValueReport> InventoryAsync(Actor actor, DateTimeOffset from, DateTimeOffset to, AreaFilter? filter, CancellationToken ct)
    {
        var facts = await queries.InventoryAsync(actor.TenantId, actor.BranchId, from, to, ct, filter);
        var changed = InventoryValue.NeedCosts(facts.Flows);
        var costs = changed.Count == 0 ? new Dictionary<StockPlace, decimal>()
            : InventoryValue.CostsAfter(await queries.InventoryCostsAsync(actor.BranchId, changed.Select(p => p.ProductId).ToHashSet(), to, ct));
        return InventoryValue.Build(facts.Items, facts.Balances, facts.Flows, costs, facts.Counted);
    }

    /// <summary>The report as CSV (needs reports.export).</summary>
    public async Task<ExportFile> ExportAsync(ReportKind kind, DateOnly from, DateOnly to, Guid? approvalId = null, CancellationToken cancellationToken = default,
        BusinessArea? area = null)
    {
        await authorization.EnsureAsync(Permissions.ReportsExport, approvalId, cancellationToken);
        var table = await RunAsync(kind, from, to, null, cancellationToken, area);
        var prefix = area is { } a ? $"{a.ToString().ToLowerInvariant()}-" : string.Empty;
        return ToCsv(table, $"report-{prefix}{kind.ToString().ToLowerInvariant()}");
    }

    internal static ExportFile ToCsv(ReportTable table, string name)
    {
        var sb = new StringBuilder();
        if (table.Header is { } header)
        {
            Csv.AppendRecord(sb, [table.Title]);
            foreach (var line in header)
            {
                Csv.AppendRecord(sb, [Csv.ProtectText(line)]);
            }

            Csv.AppendRecord(sb, [$"Period {table.From:yyyy-MM-dd} to {table.To:yyyy-MM-dd}"]);
        }

        Csv.AppendRecord(sb, table.Columns);
        foreach (var row in table.Rows)
        {
            Csv.AppendRecord(sb, row);
        }

        if (table.Totals is { } totals)
        {
            Csv.AppendRecord(sb, totals);
        }

        return new ExportFile($"{name}-{table.From:yyyyMMdd}-{table.To:yyyyMMdd}.csv", sb.ToString(), table.Rows.Count);
    }

    /// <summary>A printable summary of a report (first columns, totals) for the receipt printer.</summary>
    public static ReceiptDocument ToReceipt(ReportTable table, PaperWidth width, int maxRows = 40)
    {
        ArgumentNullException.ThrowIfNull(table);
        var cols = width == PaperWidth.Mm58 ? 32 : 48;
        var lines = (table.Header ?? []).Select(h => (ReceiptLine)new ReceiptTextLine(h, ReceiptAlignment.Center)).ToList();
        lines.AddRange(new List<ReceiptLine>
        {
            new ReceiptTextLine(table.Title.ToUpperInvariant(), ReceiptAlignment.Center, Bold: true),
            new ReceiptTextLine(table.From == table.To ? Day(table.From) : $"{Day(table.From)} to {Day(table.To)}", ReceiptAlignment.Center),
            new ReceiptTextLine(new string('-', cols)),
        });
        if (table.Header is not null && table.Columns.Count > 4)
        {
            // BIR reports print every column: one block per row.
            void Block(IReadOnlyList<string> row, bool bold)
            {
                lines.Add(new ReceiptTextLine(row[0], Bold: true));
                for (var i = 1; i < row.Count; i++)
                {
                    if (row[i].Length > 0)
                    {
                        lines.Add(new ReceiptColumnsLine("  " + table.Columns[i], row[i], bold));
                    }
                }

                lines.Add(new ReceiptSeparatorLine());
            }

            foreach (var row in table.Rows)
            {
                Block(row, false);
            }

            if (table.Totals is { } sums)
            {
                Block(sums, true);
            }

            if (table.Note is not null)
            {
                lines.Add(new ReceiptTextLine(table.Note));
            }

            lines.Add(new ReceiptFeedLine(3));
            return new ReceiptDocument(width, lines);
        }

        static string Fit(string s, int n) => s.Length <= n ? s : s[..n];
        foreach (var row in table.Rows.Take(maxRows))
        {
            var label = row.Count > 0 ? row[0] : string.Empty;
            var value = row.Count > 1 ? row[^1] : string.Empty;
            if (table.Columns.Count > 2 && row.Count > 2 && string.IsNullOrEmpty(value))
            {
                value = row[^2];
            }

            var room = Math.Max(cols - value.Length - 1, 4);
            lines.Add(new ReceiptTextLine(Fit(label, room).PadRight(room) + " " + value));
        }

        if (table.Rows.Count > maxRows)
        {
            lines.Add(new ReceiptTextLine($"... {table.Rows.Count - maxRows} more rows (export CSV)"));
        }

        if (table.Totals is { } totals)
        {
            lines.Add(new ReceiptTextLine(new string('-', cols)));
            var value = totals.LastOrDefault(v => !string.IsNullOrEmpty(v)) ?? string.Empty;
            var room = Math.Max(cols - value.Length - 1, 4);
            lines.Add(new ReceiptTextLine(Fit(totals[0], room).PadRight(room) + " " + value, Bold: true));
        }

        return new ReceiptDocument(width, lines);
    }

    private async Task<(TimeZoneInfo Zone, DateTimeOffset From, DateTimeOffset To)> BoundsAsync(Actor actor, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from)
        {
            throw new ValidationException("The end date is before the start date.");
        }

        if (to.DayNumber - from.DayNumber > 366)
        {
            throw new ValidationException("Choose a period of at most a year.");
        }

        var zone = await support.ZoneAsync(actor, ct);
        return (zone, StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To);
    }

    internal static decimal NetSales(SalesAggregate s) => s.Total - s.Vat - (s.ReturnTotal - s.ReturnVat);

    private static bool IsLow(StockAggregate x) => x.ReorderLevel > 0 && x.OnHand > 0 && x.OnHand <= x.ReorderLevel;

    internal sealed record DayTotal(DateOnly Day, int Sales, decimal Total, decimal Vat, decimal Cost, decimal VatableSales, decimal VatExemptSales,
        decimal ZeroRatedSales, decimal RegularDiscounts, decimal SpecialDiscounts, decimal Gross);

    /// <summary>Every store-local day of the period, with the hours that fall in it.</summary>
    internal static IReadOnlyList<DayTotal> Days(IReadOnlyList<HourAggregate> hours, TimeZoneInfo zone, DateOnly from, DateOnly to)
    {
        var byDay = hours.GroupBy(h => StoreTime.Day(h.HourUtc, zone)).ToDictionary(g => g.Key);
        var result = new List<DayTotal>();
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            var g = byDay.GetValueOrDefault(d)?.ToList() ?? [];
            result.Add(new DayTotal(d, g.Sum(h => h.Sales), g.Sum(h => h.Total), g.Sum(h => h.Vat), g.Sum(h => h.Cost), g.Sum(h => h.VatableSales),
                g.Sum(h => h.VatExemptSales), g.Sum(h => h.ZeroRatedSales), g.Sum(h => h.RegularDiscounts), g.Sum(h => h.SpecialDiscounts), g.Sum(h => h.Gross)));
        }

        return result;
    }

    private static string Label(GroupAggregate r) => r.Detail is null ? r.Name : $"{r.Name} ({r.Detail})";

    internal static IReadOnlyList<string> Row(params string[] cells) => cells;

    internal static string M(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    internal static string Q(decimal v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    internal static string Count(int v) => v.ToString(CultureInfo.InvariantCulture);

    internal static string Pct(decimal part, decimal whole) => whole == 0 ? string.Empty : (part / whole * 100m).ToString("0.0", CultureInfo.InvariantCulture);

    internal static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static string Local(DateTimeOffset utc, TimeZoneInfo zone) =>
        StoreTime.ToLocal(utc, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
