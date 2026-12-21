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

public sealed record ParkedInboxEvent(Guid Id, Guid SourceDeviceId, string EventType, Guid AggregateId, DateTimeOffset ReceivedAt, string? Error);

public sealed record DeviceSyncSummary(Guid DeviceId, string? DeviceName, Guid? TenantId, DateTimeOffset? LastReceivedAt, int Pending,
    int Processed, int Parked);

/// <summary>
/// Server side: reads the inbox and writes the cloud tables. Every write is idempotent (insert-if-missing, set-once
/// updates), so an event processed twice after a crash changes nothing.
/// </summary>
public interface ICloudInboxProcessing
{
    /// <summary>Pending rows, oldest received first.</summary>
    Task<IReadOnlyList<PendingInboxEvent>> NextPendingAsync(int max, CancellationToken cancellationToken = default);

    Task MarkProcessedAsync(Guid inboxId, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Set aside with the reason; it never blocks the rows behind it and shows in the admin list.</summary>
    Task MarkParkedAsync(Guid inboxId, string error, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task UpsertSaleAsync(CloudSaleRow sale, CancellationToken cancellationToken = default);

    Task MarkSaleVoidedAsync(Guid tenantId, Guid saleId, DateTimeOffset voidedAt, string? voidNumber, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ParkedInboxEvent>> ListParkedAsync(int max, CancellationToken cancellationToken = default);

    /// <summary>Puts parked rows back to pending (after a server fix). Returns how many.</summary>
    Task<int> RequeueParkedAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeviceSyncSummary>> DeviceSummaryAsync(CancellationToken cancellationToken = default);
}
