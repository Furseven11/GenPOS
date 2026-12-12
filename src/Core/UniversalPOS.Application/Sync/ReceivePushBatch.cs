using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Server side of <c>POST /api/sync/push</c> (Sprint 01: store only, no processing).
/// Idempotent by event id: a repeated batch never creates duplicates.
/// </summary>
public sealed class ReceivePushBatchHandler(ISyncInboxStore inbox, IIdGenerator ids, IClock clock)
{
    public async Task<PushBatchResponse> HandleAsync(
        Guid sourceDeviceId,
        PushBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var receivedAt = clock.UtcNow;
        var results = new List<SyncEventAck>(request.Events.Count);

        foreach (var e in request.Events)
        {
            var stored = await inbox.TryAddAsync(
                new InboxEvent(
                    ids.NewId(),
                    e.EventId,
                    sourceDeviceId,
                    request.BatchId,
                    e.EventType,
                    e.AggregateType,
                    e.AggregateId,
                    e.SchemaVersion,
                    e.Payload.GetRawText(),
                    e.OccurredAt.ToUniversalTime(),
                    receivedAt),
                cancellationToken);

            results.Add(new SyncEventAck(e.EventId, stored ? SyncAckStatus.Accepted : SyncAckStatus.Duplicate, null));
        }

        return new PushBatchResponse(request.BatchId, receivedAt, results);
    }
}
