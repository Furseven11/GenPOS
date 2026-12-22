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

public sealed record SyncChangeDto(long Sequence, string EventType, string AggregateType, Guid AggregateId, JsonElement Payload);

public sealed record PullResponse(string Stream, long Cursor, bool HasMore, IReadOnlyList<SyncChangeDto> Changes);
