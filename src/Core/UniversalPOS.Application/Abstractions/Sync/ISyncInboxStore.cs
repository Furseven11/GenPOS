namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>Server side: stores pushed events keyed by event id.</summary>
public interface ISyncInboxStore
{
    /// <summary>Stores the event unless one with the same <see cref="InboxEvent.EventId"/> exists.</summary>
    /// <returns>true if stored, false if it was a duplicate.</returns>
    Task<bool> TryAddAsync(InboxEvent inboxEvent, CancellationToken cancellationToken = default);
}

public sealed record InboxEvent(
    Guid Id,
    Guid EventId,
    Guid SourceDeviceId,
    Guid? BatchId,
    string EventType,
    string AggregateType,
    Guid AggregateId,
    int SchemaVersion,
    string PayloadJson,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt,
    Guid? TenantId = null,
    Guid? BranchId = null);
