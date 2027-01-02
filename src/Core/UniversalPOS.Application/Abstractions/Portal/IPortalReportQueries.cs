using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 10 Step 2 part B: the portal's report tabs. Like IPortalQueries, every method takes the tenant from the signed-in
// portal user and an optional store id that the implementation checks against that tenant.

/// <summary>Money totals of a period for profit: sales (not voided), returns, expenses (not voided) and delivery commission.</summary>
public sealed record PortalMoneyTotals(
    decimal SalesTotal,
    decimal SalesVat,
    decimal SalesCost,
    int ReturnCount,
    decimal ReturnTotal,
    decimal ReturnVat,
    decimal ReturnCost,
    int ExpenseCount,
    decimal Expenses,
    decimal ChannelCommission);

public sealed record PortalPaymentTotal(string MethodName, int Count, decimal Amount);

public sealed record PortalZRow(string StoreName, string DeviceName, long Counter, DateOnly BusinessDate, decimal Net, decimal PreviousGrandTotal,
    decimal PresentGrandTotal, DateTimeOffset OccurredAt);

public sealed record PortalStockRow(Guid StoreId, string StoreName, Guid ProductId, string Sku, string Name, string? Unit, decimal OnHand,
    decimal ReorderLevel, DateTimeOffset? LastMovementAt)
{
    /// <summary>The service that has it (docs/SPRINT-39.md).</summary>
    public BusinessArea Service { get; init; } = BusinessArea.Store;
}

public sealed record PortalParty(Guid Id, string Code, string Name, decimal CreditLimit, int TermsDays, string Status);

/// <summary>One signed ledger line: a charge or delivery is positive, a payment negative.</summary>
public sealed record PortalLedgerLine(Guid PartyId, decimal Amount, DateOnly? DueDate, DateTimeOffset OccurredAt);

public sealed record PortalServiceTotal(string Kind, string Provider, int Count, decimal Amount, decimal Fee, decimal Commission);

public sealed record PortalExpenseTotal(string Category, int Count, decimal Amount);

/// <summary>Food totals by order type or delivery channel ("Group" says which).</summary>
public sealed record PortalFoodTotal(string Group, string Label, int Count, decimal Total, decimal Commission, int Guests);

/// <summary>One sale for the monthly file (grouped by the store's local day by the caller).</summary>
public sealed record PortalSaleFacts(Guid StoreId, DateTimeOffset OccurredAt, decimal Gross, decimal Discounts, decimal SpecialDiscounts,
    decimal VatExemptions, decimal VatableSales, decimal Vat, decimal VatExemptSales, decimal ZeroRatedSales, decimal Total, bool Voided);

public sealed record PortalReturnFacts(Guid StoreId, DateTimeOffset OccurredAt, decimal Total);

/// <summary>One row of the server's transfer log, in log order (<paramref name="Seq"/>).</summary>
public sealed record PortalTransferEvent(long Seq, Guid TransferId, string Kind, string PayloadJson);

/// <summary>One row of the server's store log (Sprint 14): a job, reservation or installment with one of its steps.</summary>
public sealed record PortalStoreEvent(string StoreName, string Kind, Guid AggregateId, string PayloadJson);

public sealed record PortalSalespersonTotal(Guid UserId, string Name, int Sales, decimal Quantity, decimal Amount);

/// <summary>What the newest copy of a product says about its business. <paramref name="Areas"/> is null from an app before 0.27.0.</summary>
public sealed record PortalProductArea(Guid Id, string? Areas, string? Type, string? SerialTracking)
{
    /// <summary>The branches that sell it (docs/SPRINT-44.md); empty = all of them.</summary>
    public IReadOnlyList<Guid> SoldAt { get; init; } = [];
}

/// <summary>Which sale lines one business sold. The last three only matter for Store and for Computers and gadgets.</summary>
/// <param name="GadgetsOnlyStores">Stores that sell gadgets and no other goods: everything on their Sell till is gadgets.</param>
/// <param name="SplitStores">Stores that sell both on the Sell till: there the product decides.</param>
/// <param name="GadgetProducts">For Computers and gadgets the products it lists; for Store the products only gadgets lists.</param>
public sealed record PortalSoldBy(BusinessArea Business, Guid[] GadgetsOnlyStores, Guid[] SplitStores, Guid[] GadgetProducts);

/// <summary>What one business sold of a product, less returns.</summary>
public sealed record PortalSoldProduct(Guid ProductId, string Sku, string Name, decimal Quantity, decimal Net, decimal Vat, decimal Cost);

/// <param name="Sales">Sales with something of the service; one with two services counts in both.</param>
public sealed record PortalServiceSales(BusinessArea Service, int Sales, decimal Amount);

/// <summary>A sale as one service sees it, or as a whole.</summary>
/// <param name="Services">Every service with something on it.</param>
/// <param name="Amount">Of the service's own items; the total for the whole business.</param>
/// <param name="Lines">Likewise.</param>
public sealed record PortalServiceSale(Guid Id, string Number, string? SeriesNumber, DateTimeOffset OccurredAt, string StoreName, string DeviceName, decimal Amount,
    decimal Discounts, int Lines, BusinessArea Services, string? OrderType, string? OrderCode, DateTimeOffset? VoidedAt, string? VoidNumber);

public interface IPortalReportQueries
{
    /// <summary>What each service sold, less nothing: returns have their own report. Voided sales are left out.</summary>
    Task<IReadOnlyList<PortalServiceSales>> ServiceTotalsAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, PortalSoldBy by,
        CancellationToken cancellationToken = default);

    /// <param name="by">Its business is the service to show; none = every sale as a whole.</param>
    Task<IReadOnlyList<PortalServiceSale>> ServiceSalesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, PortalSoldBy by, int max,
        CancellationToken cancellationToken = default);

    /// <summary>Which of these modules have records from any time that their own report can show. Voided ones don't count.</summary>
    /// <param name="modules">Names from <see cref="UniversalPOS.Domain.Licensing.PlanFeatures"/>.</param>
    Task<IReadOnlySet<string>> ModulesWithRecordsAsync(Guid tenantId, IReadOnlyCollection<string> modules, CancellationToken cancellationToken = default);

    /// <summary>Every product of the business with the businesses it belongs to.</summary>
    Task<IReadOnlyList<PortalProductArea>> ProductAreasAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Products sold by one business, highest amount first, and how many sales they were on.</summary>
    Task<(int Sales, IReadOnlyList<PortalSoldProduct> Products)> SoldAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        PortalSoldBy by, CancellationToken cancellationToken = default);

    /// <summary>
    /// Money by counter and store-local day, and the expenses by store and day, for the profit page. Expenses go by their spent-on date.
    /// </summary>
    Task<(IReadOnlyList<PortalProfitDay> Days, IReadOnlyList<PortalExpenseDay> Expenses)> ProfitDaysAsync(Guid tenantId, Guid? storeId,
        DateTimeOffset fromUtc, DateTimeOffset toUtc, DateOnly fromDay, DateOnly toDayExclusive, TimeZoneInfo zone, CancellationToken cancellationToken = default);

    /// <summary>What each counter sold, by product. Recorded costs are given as they are, also when they are zero.</summary>
    Task<IReadOnlyList<PortalProfitLine>> ProfitLinesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>All steps of the jobs, reservations and installments with something uploaded since <paramref name="sinceUtc"/>.</summary>
    Task<IReadOnlyList<PortalStoreEvent>> StoreEventsAsync(Guid tenantId, Guid? storeId, DateTimeOffset sinceUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Completed sales with a salesperson; voided ones are left out, returns are not taken off.</summary>
    Task<IReadOnlyList<PortalSalespersonTotal>> SalespeopleAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Entries of the units that were sold more than once, or sold without ever being scanned in.</summary>
    Task<IReadOnlyList<UniversalPOS.Application.Sync.CloudSerialEntry>> SuspectSerialsAsync(Guid tenantId, int maxUnits, CancellationToken cancellationToken = default);

    /// <summary>Entries of the units with this serial, in all stores.</summary>
    Task<IReadOnlyList<UniversalPOS.Application.Sync.CloudSerialEntry>> SerialAsync(Guid tenantId, string serial, CancellationToken cancellationToken = default);

    /// <summary>The whole log of every transfer sent since <paramref name="sinceUtc"/> from or to the store (or any store).</summary>
    Task<IReadOnlyList<PortalTransferEvent>> TransfersAsync(Guid tenantId, Guid? storeId, DateTimeOffset sinceUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Expenses are filtered by their spent-on date (store-local), the rest by time.</summary>
    Task<PortalMoneyTotals> MoneyAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, DateOnly fromDay,
        DateOnly toDayExclusive, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalPaymentTotal>> PaymentsAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalZRow>> ZReadingsAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, int max,
        CancellationToken cancellationToken = default);

    /// <summary>On hand per store and product: the sum of the uploaded stock movements, with the store's reorder level.</summary>
    Task<IReadOnlyList<PortalStockRow>> StockAsync(Guid tenantId, Guid? storeId, CancellationToken cancellationToken = default);

    /// <summary>Customers (kind "customer") or suppliers ("supplier") with every ledger line (of one store, or all).</summary>
    Task<(IReadOnlyList<PortalParty> Parties, IReadOnlyList<PortalLedgerLine> Lines)> LedgerAsync(Guid tenantId, string kind, Guid? storeId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalServiceTotal>> ServicesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalExpenseTotal>> ExpensesAsync(Guid tenantId, Guid? storeId, DateOnly fromDay, DateOnly toDayExclusive,
        CancellationToken cancellationToken = default);

    /// <param name="fast">True: fast food and café orders; false: carinderia bills.</param>
    Task<IReadOnlyList<PortalFoodTotal>> FoodAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, bool fast,
        CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<PortalSaleFacts> Sales, IReadOnlyList<PortalReturnFacts> Returns)> MonthFactsAsync(Guid tenantId, Guid? storeId,
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);
}
