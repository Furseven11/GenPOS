namespace UniversalPOS.Application.Abstractions.Portal;

/// <summary>A store of the signed-in owner's business, for the portal's store picker.</summary>
public sealed record PortalStore(Guid Id, string Code, string Name, string TimeZone);

/// <summary>Sales totals for one store or one device over a period (voided sales are counted apart).</summary>
public sealed record PortalSalesTotals(
    Guid Id,
    string Name,
    string? StoreName,
    int SalesCount,
    decimal NetSales,
    decimal Discounts,
    decimal Vat,
    int VoidCount,
    decimal VoidAmount,
    DateTimeOffset? LastSaleAt);

/// <summary>Net sales in one bucket of the chart (an hour for one day, a day for longer periods).</summary>
public sealed record PortalSalesBucket(DateTimeOffset Start, decimal NetSales, int SalesCount);

/// <summary>One device as the portal lists it: identity, sync health and whether it is blocked.</summary>
public sealed record PortalDevice(
    Guid Id,
    string Name,
    Guid StoreId,
    string StoreName,
    string Platform,
    string AppVersion,
    DateTimeOffset? LastSeenAt,
    DateTimeOffset? LastUploadAt,
    int Waiting,
    int Done,
    int Parked,
    bool IsBlocked,
    DateTimeOffset? BlockedAt,
    string? BlockedReason = null)
{
    /// <summary>The device went to another branch and is a new counter there (docs/SPRINT-30.md).</summary>
    public bool IsMoved => IsBlocked && BlockedReason?.StartsWith(UniversalPOS.Application.Devices.MoveDeviceHandler.MovedReason, StringComparison.Ordinal) == true;

    /// <summary>The owner reset the device: it left the business and started as new (docs/SPRINT-45.md).</summary>
    public bool IsReset => IsBlocked && BlockedReason == UniversalPOS.Application.Devices.LeaveAccountHandler.ResetReason;

    /// <summary>The last complete sync, also when there was nothing new to send. Null until the first upload.</summary>
    public DateTimeOffset? LastSyncAt => LastUploadAt is { } up && LastSeenAt is { } seen && seen > up ? seen : LastUploadAt;
}

public sealed record PortalParkedRecord(Guid Id, string DeviceName, string EventType, DateTimeOffset OccurredAt, DateTimeOffset ReceivedAt, string? Error);

public sealed record PortalSaleRow(Guid Id, string Number, string? SeriesNumber, DateTimeOffset OccurredAt, string StoreName, string DeviceName,
    decimal Total, decimal Discounts, int LineCount, string? OrderType, DateTimeOffset? VoidedAt, string? VoidNumber);

/// <summary>
/// Read side of the owner portal (Sprint 10 Step 2). Every method is scoped to one business (tenant) that the caller
/// takes from the signed-in portal user, never from the request. Store ids are checked against that business.
/// </summary>
public interface IPortalQueries
{
    Task<IReadOnlyList<PortalStore>> StoresAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<string?> BusinessNameAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalSalesTotals>> SalesByStoreAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalSalesTotals>> SalesByDeviceAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Completed, not voided sales of the period, for the chart (bucketed by the caller).</summary>
    Task<IReadOnlyList<(DateTimeOffset OccurredAt, decimal Total)>> SaleTimesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc,
        DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalSaleRow>> SalesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, int max,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalDevice>> DevicesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalParkedRecord>> ParkedAsync(Guid tenantId, int max, CancellationToken cancellationToken = default);

    /// <summary>Puts this business's parked records back in line. Returns how many.</summary>
    Task<int> RequeueParkedAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<string?> TenantCodeAsync(Guid tenantId, CancellationToken cancellationToken = default);
}

/// <summary>Append-only, hash-chained record of what portal users did (sign-ins, blocks, codes).</summary>
public interface IPortalAuditLog
{
    Task WriteAsync(Guid? tenantId, Guid? userId, string action, string? detail, CancellationToken cancellationToken = default);
}
