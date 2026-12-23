using System.Text.Json;

namespace UniversalPOS.Contracts.Sync;

/// <summary>One outbox event as sent from a device to the cloud.</summary>
public sealed record SyncEventDto(
    Guid EventId,
    string EventType,
    string AggregateType,
    Guid AggregateId,
    int SchemaVersion,
    DateTimeOffset OccurredAt,
    JsonElement Payload);

/// <param name="DeviceId">
/// Sprint 01 only: the sending device. From Phase 6 the server takes the device from the authenticated
/// device credential and ignores/validates this value; it is never trusted for tenant or branch scope.
/// </param>
/// <param name="AppVersion">
/// The app version the device runs now (from Sprint 10), so the portal shows it after an update and not only the version
/// at linking. Optional: older apps don't send it. Shown only; never used for access decisions.
/// </param>
public sealed record PushBatchRequest(Guid BatchId, Guid DeviceId, IReadOnlyList<SyncEventDto> Events, string? AppVersion = null);

public enum SyncAckStatus
{
    Accepted = 1,
    Duplicate = 2,
    Rejected = 3,
}

public sealed record SyncEventAck(Guid EventId, SyncAckStatus Status, string? Error);

public sealed record PushBatchResponse(Guid BatchId, DateTimeOffset ReceivedAt, IReadOnlyList<SyncEventAck> Results);

/// <summary>
/// One master-data record as the server holds it now (Sprint 10 Step 3). <paramref name="Kind"/> is unit, category, brand,
/// price_list, product or price. <paramref name="RowVersion"/> is the server's version, which wins over a lower local one;
/// the payload has the same shape the devices upload.
/// </summary>
public sealed record SyncChangeDto(long Sequence, string Kind, Guid Id, long RowVersion, JsonElement Payload);

/// <summary>A page of changes after <c>after</c>; ask again with <paramref name="Cursor"/> while <paramref name="HasMore"/>.</summary>
public sealed record PullResponse(string Stream, long Cursor, bool HasMore, IReadOnlyList<SyncChangeDto> Changes);

/// <summary>The sending device calls a stock transfer off (Sprint 13).</summary>
/// <param name="EntryId">Id of the cancellation the device will record; the same id comes back when it asks again.</param>
public sealed record CancelTransferRequest(Guid EntryId, DateTimeOffset At, Guid UserId, string? UserName);

/// <param name="EntryId">The id to record the cancellation under: the first one asked for this transfer.</param>
public sealed record CancelTransferResponse(Guid EntryId);

/// <summary>What the business knows about a serial number in all its stores (Sprint 14), newest unit first.</summary>
public sealed record SerialLookupResponse(IReadOnlyList<SerialLookupUnit> Units);

/// <param name="State">As shown on the screen ("Sold", "In stock").</param>
public sealed record SerialLookupUnit(string StoreName, Guid ProductId, string Sku, string ProductName, string Serial, string? Serial2, string State,
    string? SupplierName, string? SaleNumber, DateTimeOffset? SoldAt, DateOnly? ReplaceUntil, DateOnly? WarrantyUntil, string? WarrantyBy,
    IReadOnlyList<SerialLookupStep> Steps);

public sealed record SerialLookupStep(DateTimeOffset At, string What, string? Number, string? Party);
