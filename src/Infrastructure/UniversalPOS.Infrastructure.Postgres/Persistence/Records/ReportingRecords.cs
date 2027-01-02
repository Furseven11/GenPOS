using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Records;

// Sprint 10 Step 2 part B: the rest of the devices' records, filed for the owner portal (schema `reporting`).
// Every row carries tenant_id (and branch_id where it belongs to a store). Transactions are written once from the
// device's event and never changed except a set-once void; master data rows keep the highest row_version seen.

/// <summary>One payment line of a completed sale.</summary>
public sealed class CloudSalePaymentRecord
{
    public Guid SaleId { get; set; }
    public int LineNumber { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public string MethodCode { get; set; } = null!;
    public string MethodName { get; set; } = null!;
    public decimal Amount { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

/// <summary>One line of a completed sale (Sprint 15): what each business sold. Quantity is in the product's base unit.</summary>
public sealed class CloudSaleLineRecord
{
    public Guid TenantId { get; set; }
    public Guid SaleId { get; set; }
    public int LineNumber { get; set; }
    public Guid ProductId { get; set; }
    public string Sku { get; set; } = null!;
    public string Name { get; set; } = null!;
    public decimal Quantity { get; set; }
    public decimal Net { get; set; }
    public decimal Vat { get; set; }
    public decimal Cost { get; set; }
}

/// <summary>One line of a return, with positive amounts.</summary>
public sealed class CloudSaleReturnLineRecord
{
    public Guid TenantId { get; set; }
    public Guid ReturnId { get; set; }
    public int LineNumber { get; set; }
    public Guid ProductId { get; set; }
    public string Sku { get; set; } = null!;
    public decimal Quantity { get; set; }
    public decimal Net { get; set; }
    public decimal Vat { get; set; }
    public decimal Cost { get; set; }
}

/// <summary>A return/refund against a sale (its own series on the device).</summary>
public sealed class CloudSaleReturnRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid? SaleId { get; set; }
    public string Number { get; set; } = null!;
    public string? SeriesNumber { get; set; }
    public decimal Total { get; set; }
    public decimal Vat { get; set; }
    public decimal CostTotal { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

/// <summary>One stock movement (sale, return, void, delivery, count, damage …), signed, in the product's base unit.</summary>
public sealed class CloudStockMovementRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public string Type { get; set; } = null!;
    public decimal QuantityDelta { get; set; }
    public decimal UnitCost { get; set; }
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Order in which the server filed it, the store's devices download by it (docs/SPRINT-20.md).</summary>
    public long Seq { get; set; }
    public Guid? DeviceId { get; set; }
    public Guid? UserId { get; set; }
    public Guid? UnitId { get; set; }
    public decimal? QuantityEntered { get; set; }
    public Guid? DocumentId { get; set; }
    public string? Reason { get; set; }
    public Guid? ReversalOfId { get; set; }

    /// <summary>The service whose stock changed (docs/SPRINT-39.md).</summary>
    public BusinessArea Area { get; set; }
}

/// <summary>The services a branch runs, as its counters last said (docs/SPRINT-39.md). No row = never asked, every service.</summary>
public sealed class CloudStoreServicesRecord
{
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public BusinessArea Areas { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Stock of a product in one service of a store: all its movements added up, written together with each of them.</summary>
public sealed class CloudStockBalanceRecord
{
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public BusinessArea Area { get; set; }
    public decimal OnHand { get; set; }
    public decimal AverageCost { get; set; }
    public long MovementCount { get; set; }
}

/// <summary>
/// Stock received, corrected or counted by the owner on the portal (docs/SPRINT-23.md). Its lines are the stock movements that carry
/// its id; those have no device. Never changed: a mistake is taken back by a second document that points at it.
/// </summary>
public sealed class CloudPortalStockDocumentRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }

    /// <summary>WEB-000001, without gaps per store.</summary>
    public string Number { get; set; } = null!;
    public string Type { get; set; } = null!;
    public string? Supplier { get; set; }
    public string? Reference { get; set; }
    public string? Reason { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset PostedAt { get; set; }

    /// <summary>The portal user.</summary>
    public Guid PostedBy { get; set; }
    public Guid? ReversalOfId { get; set; }

    /// <summary>Remarks on a delivery's lines: movement id to text (docs/SPRINT-32.md).</summary>
    public string? LineRemarks { get; set; }

    /// <summary>The service it was made in; null for one from before docs/SPRINT-39.md.</summary>
    public BusinessArea? Area { get; set; }

    /// <summary>The service the goods went to, for a transfer between two services of the branch.</summary>
    public BusinessArea? ToArea { get; set; }
}

/// <summary>A delivery the owner has not finished (docs/SPRINT-32.md): what was typed, nothing more. Gone once received or thrown away.</summary>
public sealed class CloudDeliveryDraftRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PageId { get; set; }
    public int Items { get; set; }
    public string Content { get; set; } = null!;
    public DateTimeOffset KeptAt { get; set; }
    public Guid KeptBy { get; set; }
}

/// <summary>
/// An almost-out item a till has in its cart, or sold and not filed yet (docs/SPRINT-21.md). Short-lived: replaced with every question
/// of the till, and it ends by itself.
/// </summary>
public sealed class CloudStockHoldRecord
{
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid ProductId { get; set; }

    /// <summary>The stock movement of a sold piece; empty for a piece in the cart. Counts only until that movement is filed.</summary>
    public Guid MovementId { get; set; }
    public BusinessArea Area { get; set; }
    public decimal Quantity { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>A store's last-piece check (docs/SPRINT-21.md). No row = off.</summary>
public sealed class CloudStockRulesRecord
{
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public bool LastPieceOn { get; set; }
    public decimal AlmostOut { get; set; }
    public bool OfflineNeedsManager { get; set; }
    public Guid UpdatedBy { get; set; }
    public Guid UpdatedByDevice { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>How many days before an expiration date the branch wants to know (docs/SPRINT-51.md).</summary>
    public int ExpiryDays { get; set; }
}

/// <summary>Goods of one item with the same expiration date (docs/SPRINT-51.md). Filed by reporting.file_stock_expiry; only ever closed.</summary>
public sealed class CloudStockExpiryRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public BusinessArea Area { get; set; }
    public DateOnly ExpiresOn { get; set; }
    public decimal Quantity { get; set; }
    public Guid? MovementId { get; set; }
    public Guid? DocumentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>In the same order as the stock changes; new when it is closed, so the counters get it again.</summary>
    public long Seq { get; set; }

    /// <summary>A note of the server only: sold out before it expired, so the lists need not look at it again.</summary>
    public bool UsedUp { get; set; }
}

/// <summary>
/// A delivery from a supplier, received on a counter or the portal (docs/SPRINT-54.md). Filed by reporting.file_delivery; afterwards only what is still to pay changes, and
/// once the day it was cancelled. Its items are the stock changes with its id.
/// </summary>
public sealed class CloudDeliveryRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }

    /// <summary>Null: received on the portal.</summary>
    public Guid? DeviceId { get; set; }
    public string Number { get; set; } = null!;
    public string? Supplier { get; set; }

    /// <summary>Where the supplier's account has a line for it.</summary>
    public Guid? SupplierId { get; set; }

    /// <summary>The number on the supplier's own receipt.</summary>
    public string? Reference { get; set; }
    public string? Notes { get; set; }
    public BusinessArea Area { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public decimal Total { get; set; }
    public int Items { get; set; }

    /// <summary>Still to pay, the supplier's oldest delivery paid first; null when nobody recorded whether it was paid.</summary>
    public decimal? Owed { get; set; }
    public DateOnly? DueDate { get; set; }

    /// <summary>In the same order as the stock changes; new with every change, so the counters get it again.</summary>
    public long Seq { get; set; }
}

/// <summary>Reorder level of a product in one service of a store.</summary>
public sealed class CloudStockLevelRecord
{
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid ProductId { get; set; }
    public BusinessArea Area { get; set; }
    public decimal ReorderLevel { get; set; }
    public long RowVersion { get; set; }
    public long Seq { get; set; }

    /// <summary>When the server received it: the last one received counts, whatever the devices' clocks say.</summary>
    public DateTimeOffset SetAt { get; set; }
}

public sealed class CloudProductRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Sku { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string Type { get; set; } = null!;
    public Guid? BaseUnitId { get; set; }
    public Guid? CategoryId { get; set; }
    public bool IsActive { get; set; }
    public long RowVersion { get; set; }

    /// <summary>Deleted by the owner on the portal (docs/SPRINT-28.md): out of every list, kept for its old records.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class CloudUnitRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public long RowVersion { get; set; }
}

public sealed class CloudCategoryRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = null!;
    public long RowVersion { get; set; }

    /// <summary>Deleted by the owner on the portal (docs/SPRINT-28.md): out of every list, kept for its old records.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>A customer (utang account). Only what the portal shows; no notes or address.</summary>
public sealed class CloudCustomerRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string? Phone { get; set; }
    public decimal CreditLimit { get; set; }
    public int TermsDays { get; set; }
    public string Status { get; set; } = null!;
    public long RowVersion { get; set; }

    /// <summary>Deleted by the owner on the portal (docs/SPRINT-28.md): out of every list, kept for its old records.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>One customer ledger line: signed amount (charges positive, payments negative).</summary>
public sealed class CloudCustomerLedgerRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid CustomerId { get; set; }
    public string Type { get; set; } = null!;
    public decimal Amount { get; set; }
    public DateOnly? DueDate { get; set; }
    public string? ReferenceNumber { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

public sealed class CloudSupplierRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Code { get; set; } = null!;
    public string Name { get; set; } = null!;
    public int TermsDays { get; set; }
    public string Status { get; set; } = null!;
    public long RowVersion { get; set; }

    /// <summary>Deleted by the owner on the portal (docs/SPRINT-28.md): out of every list, kept for its old records.</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>One supplier ledger line: signed amount (deliveries positive, payments negative).</summary>
public sealed class CloudSupplierLedgerRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid SupplierId { get; set; }
    public string Type { get; set; } = null!;
    public decimal Amount { get; set; }
    public DateOnly? DueDate { get; set; }
    public string? ReferenceNumber { get; set; }
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>The delivery it is for, and the line it takes back; from the counters since docs/SPRINT-54.md.</summary>
    public Guid? DocumentId { get; set; }
    public Guid? ReversalOfId { get; set; }

    /// <summary>Only on lines written on the portal (docs/SPRINT-29.md): a note and the portal user.</summary>
    public string? Note { get; set; }
    public Guid? PostedBy { get; set; }
}

/// <summary>An e-wallet, load or bills service. Account numbers are never filed (only the provider and amounts).</summary>
public sealed class CloudServiceRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public string Number { get; set; } = null!;
    public string Kind { get; set; } = null!;
    public string ProviderName { get; set; } = null!;
    public decimal Amount { get; set; }
    public decimal Fee { get; set; }
    public decimal Commission { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
}

public sealed class CloudExpenseRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public string Number { get; set; } = null!;
    public DateOnly SpentOn { get; set; }
    public string CategoryName { get; set; } = null!;
    public string? Description { get; set; }
    public decimal Amount { get; set; }
    public string PaidFrom { get; set; } = null!;
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
}

/// <summary>One line of a device's audit trail, for the owner's Logs page (docs/SPRINT-35.md). Only ever added.</summary>
public sealed class CloudDeviceLogRecord
{
    public Guid TenantId { get; set; }

    /// <summary>The audit entry's own id on the device.</summary>
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public long Sequence { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public Guid? UserId { get; set; }
    public string Action { get; set; } = null!;
    public string Kind { get; set; } = null!;
    public bool NeedsLook { get; set; }
    public string EntityType { get; set; } = null!;
    public Guid EntityId { get; set; }

    /// <summary>JSON object of text values, only the names in <see cref="UniversalPOS.Contracts.Sync.DeviceLogFacts.Known"/>.</summary>
    public string Facts { get; set; } = null!;
    public string? Before { get; set; }
}

/// <summary>A Z-reading of a terminal (end of day), with its grand totals.</summary>
public sealed class CloudZReadingRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public long ZCounter { get; set; }
    public DateOnly BusinessDate { get; set; }
    public decimal PreviousGrandTotal { get; set; }
    public decimal PresentGrandTotal { get; set; }
    public decimal Net { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

/// <summary>A counter that has a product's picture (docs/SPRINT-42.md). The picture itself is never in the database.</summary>
public sealed class PictureHolderRecord
{
    public Guid TenantId { get; init; }

    public Guid ProductId { get; init; }

    public Guid DeviceId { get; init; }

    /// <summary>Which picture; the one it had before is replaced here.</summary>
    public string Hash { get; init; } = string.Empty;

    public DateTimeOffset At { get; init; }
}
