using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Purchasing;

public static class PurchasingEvents
{
    public const string SupplierSaved = "supplier.saved";
    public const string LedgerPosted = "supplier_transaction.posted";
    public const string PurchaseOrderSaved = "purchase_order.saved";
}

public sealed record SupplierInput(string Name, string? ContactPerson, string? Phone, string? Address, string? Tin, int? TermsDays, string? Notes);

public sealed record AddSupplierCommand(string? Code, SupplierInput Details, Guid? ApprovalId = null);

public sealed record UpdateSupplierCommand(Guid SupplierId, SupplierInput Details, SupplierStatus Status, Guid? ApprovalId = null);

public sealed record SupplierPick(Guid Id, string Code, string Name, int? TermsDays, decimal Balance);

/// <param name="Overdue">Part of the balance from deliveries past their due date.</param>
/// <param name="DueSoon">Part due in the next 7 days.</param>
public sealed record SupplierListRow(Guid Id, string Code, string Name, string? Phone, int? TermsDays, decimal Balance, decimal Overdue, decimal DueSoon,
    DateTimeOffset? LastDeliveryAt, SupplierStatus Status);

public sealed record SupplierLedgerRow(Guid Id, DateTimeOffset LocalTime, SupplierTransactionType Type, string Description, string? Reference,
    decimal Amount, decimal BalanceAfter, DateOnly? DueDate, bool CanVoid);

public sealed record SupplierDetails(Guid Id, string Code, string Name, string? ContactPerson, string? Phone, string? Address, string? Tin,
    int? TermsDays, string? Notes, SupplierStatus Status, decimal Balance, decimal Overdue, decimal DueSoon, IReadOnlyList<SupplierLedgerRow> Recent,
    long RowVersion);

public sealed record PayablesSummary(decimal TotalOwed, decimal Overdue, decimal DueSoon, int SuppliersOwed);

/// <summary>How a delivery or a supplier payment is paid.</summary>
/// <param name="MethodCode">A payment method code (CASH, GCASH, BANK …).</param>
/// <param name="FromDrawer">Cash taken from the terminal's drawer (a cash out with the payment); only for cash methods.</param>
public sealed record SupplierPaymentInput(string MethodCode, bool FromDrawer, string? Reference);

public sealed record PaySupplierCommand(Guid SupplierId, decimal Amount, SupplierPaymentInput Payment, string? Note, Guid? ApprovalId = null);

public sealed record AdjustSupplierCommand(Guid SupplierId, decimal Amount, string Reason, Guid? ApprovalId = null);

public sealed record VoidSupplierPaymentCommand(Guid TransactionId, string Reason, Guid? ApprovalId = null);

public sealed record SupplierPaymentResult(Guid TransactionId, string Number, decimal Balance, string? CashSlipNumber);

public sealed record PurchaseOrderLineInput(Guid ProductId, Guid UnitId, decimal Quantity, decimal ExpectedUnitCost);

/// <param name="OrderId">Null creates a new draft.</param>
public sealed record SavePurchaseOrderCommand(Guid? OrderId, Guid SupplierId, DateOnly? ExpectedOn, string? Notes,
    IReadOnlyList<PurchaseOrderLineInput> Lines, bool MarkOrdered, Guid? ApprovalId = null);

public sealed record PurchaseOrderRow(Guid Id, string Number, string SupplierName, PurchaseOrderStatus Status, DateTimeOffset CreatedAtLocal,
    DateOnly? ExpectedOn, decimal ExpectedTotal, int Lines);

public sealed record PurchaseOrderLineView(int LineNumber, Guid ProductId, string Sku, string Name, Guid UnitId, string UnitCode, decimal Ordered,
    decimal Received, decimal Open, decimal ExpectedUnitCost);

public sealed record PurchaseOrderDetails(Guid Id, string Number, Guid SupplierId, string SupplierName, PurchaseOrderStatus Status, DateOnly? ExpectedOn,
    string? Notes, decimal ExpectedTotal, IReadOnlyList<PurchaseOrderLineView> Lines, string Text);
