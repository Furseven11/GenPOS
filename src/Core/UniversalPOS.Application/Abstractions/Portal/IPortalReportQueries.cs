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
    decimal ReorderLevel, DateTimeOffset? LastMovementAt);

public sealed record PortalParty(Guid Id, string Code, string Name, decimal CreditLimit, int TermsDays, string Status);

/// <summary>One signed ledger line: a charge or delivery is positive, a payment negative.</summary>
public sealed record PortalLedgerLine(Guid PartyId, decimal Amount, DateOnly? DueDate, DateTimeOffset OccurredAt);

public sealed record PortalServiceTotal(string Kind, string Provider, int Count, decimal Amount, decimal Fee, decimal Commission);

public sealed record PortalExpenseTotal(string Category, int Count, decimal Amount);

/// <summary>Carinderia totals by order type or delivery channel ("Group" says which).</summary>
public sealed record PortalFoodTotal(string Group, string Label, int Count, decimal Total, decimal Commission, int Guests);

/// <summary>One sale for the monthly file (grouped by the store's local day by the caller).</summary>
public sealed record PortalSaleFacts(Guid StoreId, DateTimeOffset OccurredAt, decimal Gross, decimal Discounts, decimal SpecialDiscounts,
    decimal VatExemptions, decimal VatableSales, decimal Vat, decimal VatExemptSales, decimal ZeroRatedSales, decimal Total, bool Voided);

public sealed record PortalReturnFacts(Guid StoreId, DateTimeOffset OccurredAt, decimal Total);

/// <summary>One row of the server's transfer log, in log order (<paramref name="Seq"/>).</summary>
public sealed record PortalTransferEvent(long Seq, Guid TransferId, string Kind, string PayloadJson);

public interface IPortalReportQueries
{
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

    Task<IReadOnlyList<PortalFoodTotal>> FoodAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<PortalSaleFacts> Sales, IReadOnlyList<PortalReturnFacts> Returns)> MonthFactsAsync(Guid tenantId, Guid? storeId,
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);
}
