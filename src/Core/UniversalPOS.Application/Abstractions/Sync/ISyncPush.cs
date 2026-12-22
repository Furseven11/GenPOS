using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>One <c>sync_outbox</c> row ready to upload (device side, Sprint 10).</summary>
public sealed record OutboxItem(
    Guid EventId,
    string EventType,
    string AggregateType,
    Guid AggregateId,
    int SchemaVersion,
    string PayloadJson,
    DateTimeOffset OccurredAt,
    int RetryCount,
    DateTimeOffset? NextAttemptAt);

/// <summary>Counts for the Sync screen. Pending = not yet confirmed by the server; Rejected = refused, kept, not retried.</summary>
public sealed record OutboxSummary(int Pending, int Rejected, DateTimeOffset? OldestPendingAt, string? LastRejectError);

/// <summary>
/// Device side: reads the outbox in order and records what the server answered. Rows are never deleted: an accepted
/// row is marked acked, a refused row is kept as rejected with the reason.
/// </summary>
public interface IOutboxSender
{
    /// <summary>The oldest not-yet-acked, not-rejected rows, oldest first.</summary>
    Task<IReadOnlyList<OutboxItem>> NextBatchAsync(int max, CancellationToken cancellationToken = default);

    Task MarkAckedAsync(IReadOnlyCollection<Guid> eventIds, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task MarkRejectedAsync(Guid eventId, string error, CancellationToken cancellationToken = default);

    /// <summary>The batch could not be delivered: count one more try and wait until <paramref name="nextAttemptAt"/>.</summary>
    Task MarkFailedAsync(IReadOnlyCollection<Guid> eventIds, string error, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken = default);

    Task<OutboxSummary> SummaryAsync(CancellationToken cancellationToken = default);
}

/// <summary>Device side: <c>POST /api/sync/push</c>. Failures throw <see cref="Devices.CloudRequestException"/>.</summary>
public interface ICloudSyncApi
{
    /// <param name="body">The exact JSON bytes of the <see cref="PushBatchRequest"/> (the signature covers them).</param>
    Task<PushBatchResponse> PushAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default);

    /// <summary>Sprint 10 Step 3: master-data changes after <paramref name="after"/> (<c>GET /api/sync/pull</c>).</summary>
    Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default);
}

/// <summary>Sprint 10 Step 3c: continue another counter's numbering (restore from the cloud).</summary>
public interface ICloudCounterApi
{
    Task<CounterChoicesResponse> CountersAsync(CancellationToken cancellationToken = default);

    /// <exception cref="CloudRequestException">With the server's reason when a rule says no (status 409).</exception>
    Task<TakeOverResponse> ContinueAsync(Guid fromDeviceId, CancellationToken cancellationToken = default);
}
