using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>Server side: an inbox row waiting to be turned into cloud tables (Sprint 10).</summary>
public sealed record PendingInboxEvent(
    Guid Id,
    Guid? TenantId,
    Guid? BranchId,
    Guid SourceDeviceId,
    string EventType,
    Guid AggregateId,
    string PayloadJson,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt);

/// <summary>One completed sale in the cloud's reporting tables (snapshot from the device's sale event).</summary>
public sealed record CloudSaleRow(
    Guid Id,
    Guid TenantId,
    Guid BranchId,
    Guid DeviceId,
    Guid? UserId,
    string Number,
    string? SeriesNumber,
    DateTimeOffset OccurredAt,
    decimal Gross,
    decimal Discounts,
    decimal Total,
    decimal Vat,
    string? OrderType,
    int LineCount,
    Guid InboxEventId);

/// <summary>Step 2 part B: the rest of a sale's totals (tax breakdown, cost, carinderia) and its payments.</summary>
public sealed record CloudSaleExtras(
    decimal SpecialDiscounts,
    decimal VatExemptions,
    decimal VatableSales,
    decimal VatExemptSales,
    decimal ZeroRatedSales,
    decimal CostTotal,
    Guid? CustomerId,
    string? ChannelName,
    decimal ChannelCommission,
    int? GuestCount,
    IReadOnlyList<CloudPaymentRow> Payments,
    string? OrderCode,
    IReadOnlyList<CloudSaleLineRow> Lines);

/// <summary>One line of a sale or a return. Quantity is in the product's base unit.</summary>
public sealed record CloudSaleLineRow(int LineNumber, Guid ProductId, string Sku, string Name, decimal Quantity, decimal Net, decimal Vat, decimal Cost);

public sealed record CloudPaymentRow(int LineNumber, string MethodCode, string MethodName, decimal Amount);

public sealed record CloudReturnRow(Guid Id, Guid TenantId, Guid BranchId, Guid DeviceId, Guid? SaleId, string Number, string? SeriesNumber,
    decimal Total, decimal Vat, decimal CostTotal, DateTimeOffset OccurredAt, IReadOnlyList<CloudSaleLineRow> Lines);

public sealed record CloudMovementRow(Guid Id, Guid ProductId, string Type, decimal QuantityDelta, decimal UnitCost, DateTimeOffset OccurredAt,
    Guid DeviceId, Guid? UserId, Guid? UnitId, decimal? QuantityEntered, Guid? DocumentId, string? Reason, Guid? ReversalOfId,
    BusinessArea? Area = null);

/// <summary>An expiration date of goods (docs/SPRINT-51.md), written down or closed.</summary>
public sealed record CloudExpiryRow(Guid Id, Guid ProductId, BusinessArea? Area, DateOnly ExpiresOn, decimal Quantity, Guid? MovementId, Guid? DocumentId, DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt);

/// <summary>A delivery from a supplier (docs/SPRINT-54.md); its items are the stock changes with its id.</summary>
/// <param name="DeviceId">Null: received on the portal.</param>
/// <param name="Owed">0 when it was paid at once, null when that is not known; the supplier's account decides where it has a line.</param>
public sealed record CloudDeliveryRow(Guid Id, Guid? DeviceId, string Number, string? Supplier, string? Reference, string? Notes, BusinessArea? Area, DateTimeOffset ReceivedAt,
    decimal Total, int Items, decimal? Owed);

/// <summary>Master data the portal shows by name. Kept at the highest row_version seen (several devices may send it).</summary>
public sealed record CloudMasterRow(string Kind, Guid Id, Guid TenantId, long RowVersion, string Code, string Name, string? Extra1, string? Extra2,
    Guid? Ref1, Guid? Ref2, decimal Number1, int Number2, bool Flag);

public sealed record CloudLedgerRow(Guid Id, Guid TenantId, Guid BranchId, Guid PartyId, string Type, decimal Amount, DateOnly? DueDate,
    string? ReferenceNumber, DateTimeOffset OccurredAt, Guid? DocumentId = null, Guid? ReversalOfId = null);

public sealed record CloudServiceRow(Guid Id, Guid TenantId, Guid BranchId, Guid DeviceId, string Number, string Kind, string ProviderName,
    decimal Amount, decimal Fee, decimal Commission, DateTimeOffset OccurredAt);

public sealed record CloudExpenseRow(Guid Id, Guid TenantId, Guid BranchId, Guid DeviceId, string Number, DateOnly SpentOn, string CategoryName,
    string? Description, decimal Amount, string PaidFrom, DateTimeOffset OccurredAt);

public sealed record CloudZReadingRow(Guid Id, Guid TenantId, Guid BranchId, Guid DeviceId, long ZCounter, DateOnly BusinessDate,
    decimal PreviousGrandTotal, decimal PresentGrandTotal, decimal Net, DateTimeOffset OccurredAt);

public sealed record ParkedInboxEvent(Guid Id, Guid SourceDeviceId, string EventType, Guid AggregateId, DateTimeOffset ReceivedAt, string? Error);

public sealed record DeviceSyncSummary(Guid DeviceId, string? DeviceName, Guid? TenantId, DateTimeOffset? LastReceivedAt, int Pending,
    int Processed, int Parked);

/// <summary>
/// Server side: reads the inbox and writes the cloud tables. Every write is idempotent (insert-if-missing, set-once
/// updates), so an event processed twice after a crash changes nothing.
/// </summary>
/// <summary>A master-data record as a device uploaded it (Sprint 10 Step 3), to file in the server's master store.</summary>
/// <param name="ContentOnly">
/// The device's own copy of a record the server already has under its own id (a system role every device seeds): its
/// version means nothing here, so the same content changes nothing and any other content is a conflict the server wins.
/// </param>
public sealed record CloudMasterIn(Guid InboxId, Guid TenantId, string Kind, Guid Id, Guid? ParentId, long RowVersion, string PayloadJson,
    Guid DeviceId, DateTimeOffset At, bool ContentOnly = false);

public enum MasterFileResult
{
    /// <summary>New on the server.</summary>
    Inserted,

    /// <summary>The device's version was newer and replaced the server's.</summary>
    Updated,

    /// <summary>Nothing to do: the same record (or this event) was filed before.</summary>
    Unchanged,

    /// <summary>The server already had this version or a newer one with other content: the server's copy wins, the device's is logged.</summary>
    Conflict,
}

/// <summary>A store added or changed on a device; what activation codes and the portal's store list look at.</summary>
public sealed record CloudStoreRow(Guid Id, Guid TenantId, string Code, string Name, string? Address, string TimeZone, bool Active, long RowVersion,
    DateTimeOffset At);

public interface ICloudInboxProcessing
{
    /// <summary>Open stores of the business other than <paramref name="branchId"/>, or null when the server already knows that store.</summary>
    Task<int?> OtherStoresIfNewAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>Adds the store, or updates it when this copy is newer.</summary>
    Task SaveStoreAsync(CloudStoreRow store, CancellationToken cancellationToken = default);

    /// <summary>Accounts with records waiting, longest waiting first. Only the ids: the records are read account by account.</summary>
    Task<IReadOnlyList<Guid>> TenantsWithPendingAsync(int max, CancellationToken cancellationToken = default);

    /// <summary>Pending rows of the current account (<see cref="Devices.ITenantScope"/>), oldest received first.</summary>
    Task<IReadOnlyList<PendingInboxEvent>> NextPendingAsync(int max, CancellationToken cancellationToken = default);

    Task MarkProcessedAsync(Guid inboxId, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Set aside with the reason; it never blocks the rows behind it and shows in the admin list.</summary>
    Task MarkParkedAsync(Guid inboxId, string error, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task UpsertSaleAsync(CloudSaleRow sale, CancellationToken cancellationToken = default);

    Task MarkSaleVoidedAsync(Guid tenantId, Guid saleId, DateTimeOffset voidedAt, string? voidNumber, CancellationToken cancellationToken = default);

    // Step 2 part B. Same rules: idempotent, tenant (and store) always from the sending device.

    Task SetSaleExtrasAsync(Guid tenantId, Guid saleId, Guid branchId, DateTimeOffset occurredAt, CloudSaleExtras extras,
        CancellationToken cancellationToken = default);

    Task AddReturnAsync(CloudReturnRow row, CancellationToken cancellationToken = default);

    Task AddMovementsAsync(Guid tenantId, Guid branchId, IReadOnlyList<CloudMovementRow> movements, CancellationToken cancellationToken = default);

    /// <summary>The level received last counts; an older upload filed again changes nothing.</summary>
    /// <summary>The record as it is now: one that is known only gets closed.</summary>
    Task FileExpiryAsync(Guid tenantId, Guid branchId, CloudExpiryRow expiry, CancellationToken cancellationToken = default);

    Task SetExpiryDaysAsync(Guid tenantId, Guid branchId, int days, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>After its stock changes. A delivery that is known stays as it is.</summary>
    Task FileDeliveryAsync(Guid tenantId, Guid branchId, CloudDeliveryRow delivery, CancellationToken cancellationToken = default);

    Task CancelDeliveryAsync(Guid tenantId, Guid branchId, Guid deliveryId, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task SetReorderLevelAsync(Guid tenantId, Guid branchId, Guid productId, BusinessArea? area, decimal level, long rowVersion, DateTimeOffset receivedAt,
        CancellationToken cancellationToken = default);

    /// <summary>The services a counter chose for its branch (docs/SPRINT-39.md); the newest choice counts.</summary>
    Task SetServicesAsync(Guid tenantId, Guid branchId, BusinessArea areas, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Kind: product, unit, category, customer, supplier.</summary>
    Task UpsertMasterAsync(CloudMasterRow row, CancellationToken cancellationToken = default);

    /// <summary>Kind: customer or supplier.</summary>
    Task AddLedgerLineAsync(string kind, CloudLedgerRow row, CancellationToken cancellationToken = default);

    Task AddServiceAsync(CloudServiceRow row, CancellationToken cancellationToken = default);

    Task MarkServiceVoidedAsync(Guid tenantId, Guid id, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task AddExpenseAsync(CloudExpenseRow row, CancellationToken cancellationToken = default);

    Task MarkExpenseVoidedAsync(Guid tenantId, Guid id, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task AddZReadingAsync(CloudZReadingRow row, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ParkedInboxEvent>> ListParkedAsync(int max, CancellationToken cancellationToken = default);

    /// <summary>Puts parked rows back to pending (after a server fix). Returns how many.</summary>
    Task<int> RequeueParkedAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeviceSyncSummary>> DeviceSummaryAsync(CancellationToken cancellationToken = default);

    Task<bool> HasMasterAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Files a master-data record. Each inbox event is filed once. A higher version replaces the server's copy; the same
    /// version with the same content changes nothing; anything else is a conflict: the server's copy stays, gets a version
    /// above the device's (so devices take it on their next download) and the device's payload is logged.
    /// </summary>
    Task<MasterFileResult> FileMasterAsync(CloudMasterIn record, CancellationToken cancellationToken = default);

    /// <summary>
    /// For a device's system role: the id the server already keeps for a system role of the same code (the first one
    /// filed), remembering the device's id as an alias of it; null when the device's role is that first one.
    /// </summary>
    Task<Guid?> CanonicalSystemRoleAsync(Guid tenantId, Guid roleId, string code, CancellationToken cancellationToken = default);

    /// <summary>Device role id → the server's id for the same system role.</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> RoleAliasesAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
