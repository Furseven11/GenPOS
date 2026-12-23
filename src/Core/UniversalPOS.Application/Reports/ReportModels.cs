using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Expenses;

namespace UniversalPOS.Application.Reports;

public enum ReportPeriod
{
    Today = 1,
    Yesterday = 2,
    Last7Days = 3,
    Last30Days = 4,
    ThisMonth = 5,
    Custom = 6,
}

public enum ReportKind
{
    SalesByDay = 1,
    SalesByProduct = 2,
    SalesByCategory = 3,
    SalesByCashier = 4,
    SalesByPaymentMethod = 5,
    VoidsAndReturns = 6,
    ProfitByProduct = 10,
    ProfitByCategory = 11,
    ProfitByDay = 12,
    StockOnHand = 20,
    LowStock = 21,
    SlowMovers = 22,
    StockMovements = 23,
    CashShifts = 30,
    CustomerBalances = 40,
    SupplierBalances = 41,
    PurchasesBySupplier = 42,
    PurchasesByProduct = 43,
    ExpensesByCategory = 50,
    ExpenseList = 51,
    ServicesIncome = 60,
    ServicesList = 61,
    ServiceWallets = 62,
    FoodByOrderType = 70,
    FoodByChannel = 71,
    FoodByServer = 72,
    FoodByHour = 73,
    FoodDishes = 74,
    FoodServiceCharge = 75,
    FoodKitchenCancels = 76,
    FoodSoldOut = 77,
    FastLateOrders = 80,
    FastSizes = 81,
    FastMeals = 82,
    IngredientsUsed = 83,
    FoodCost = 84,

    // Computers and gadgets (Sprint 14)
    SalesBySalesperson = 90,
    OpenClaims = 91,
    UnitsAtSuppliers = 92,
    UnclaimedItems = 93,
    SerialsNotMatching = 94,
    LendersOwe = 95,
}

public enum BirReportKind
{
    SalesSummaryByTax = 1,
    SpecialDiscountsByType = 2,
    Voids = 3,
    Returns = 4,
    Reprints = 5,
}

/// <summary>A report as a table: the screen shows it, CSV exports it, the printer prints a summary.</summary>
/// <param name="Columns">Column titles; money columns hold invariant "0.00" values.</param>
/// <param name="Totals">The totals row (same columns), or null.</param>
public sealed record ReportTable(string Title, DateOnly From, DateOnly To, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<string>? Totals, string? Note);

public sealed record ReportOption(ReportKind Kind, string Group, string Title, bool NeedsProfit, bool UsesPeriod);

public sealed record DayPoint(DateOnly Day, decimal Sales, decimal? Profit);

public sealed record TopProduct(string Sku, string Name, decimal Quantity, decimal Sales, decimal? Profit);

/// <param name="NetSales">Sales after returns, without VAT (what profit is computed on).</param>
/// <param name="SalesWithVat">What customers paid after returns, VAT included.</param>
/// <param name="ShowsProfit">False when the user lacks reports.profit: cost and profit fields are null.</param>
public sealed record DashboardView(
    DateOnly From,
    DateOnly To,
    int SalesCount,
    decimal NetSales,
    decimal SalesWithVat,
    decimal? Cogs,
    decimal? GrossProfit,
    decimal? GrossMarginPercent,
    decimal Expenses,
    decimal? NetProfit,
    decimal? InventoryValue,
    decimal Receivables,
    decimal Payables,
    decimal PayablesOverdue,
    int LowStock,
    int OutOfStock,
    IReadOnlyList<TopProduct> TopProducts,
    IReadOnlyList<TopDebtor> TopDebtors,
    IReadOnlyList<MethodAggregate> Methods,
    IReadOnlyList<ExpenseCategoryTotal> TopExpenses,
    IReadOnlyList<DayPoint> Days,
    bool ShowsProfit);
