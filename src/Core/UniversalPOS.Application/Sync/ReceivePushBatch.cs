using System.Text.RegularExpressions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Server side of <c>POST /api/sync/push</c>: stores the batch in the inbox; <see cref="SyncInboxProcessor"/> turns it into cloud tables (Sprint 10).
/// Idempotent by event id: a repeated batch never creates duplicates.
/// </summary>
public sealed partial class ReceivePushBatchHandler(ISyncInboxStore inbox, IIdGenerator ids, IClock clock)
{
    public Task<PushBatchResponse> HandleAsync(Guid sourceDeviceId, PushBatchRequest request, CancellationToken cancellationToken = default) =>
        HandleAsync(sourceDeviceId, null, null, request, cancellationToken);

    /// <summary>
    /// Stores the batch with the tenant and branch of the authenticated device (from its token, never from the request),
    /// so the processor can check each event belongs to them (Sprint 10).
    /// </summary>
    public async Task<PushBatchResponse> HandleAsync(
        Guid sourceDeviceId,
        Guid? tenantId,
        Guid? branchId,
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
                    WithoutNulls(e.Payload.GetRawText()),
                    e.OccurredAt.ToUniversalTime(),
                    receivedAt,
                    tenantId,
                    branchId),
                cancellationToken);

            results.Add(new SyncEventAck(e.EventId, stored ? SyncAckStatus.Accepted : SyncAckStatus.Duplicate, null));
        }

        return new PushBatchResponse(request.BatchId, receivedAt, results);
    }

    /// <summary>
    /// PostgreSQL can't keep the character U+0000, which a damaged barcode or paste can leave in a name. Refusing the record would
    /// make the device send the same batch for ever and hold up everything after it, so only that character is left out.
    /// </summary>
    internal static string WithoutNulls(string json) =>
        json.Contains(@"\u0000", StringComparison.Ordinal) ? EscapedNull().Replace(json, "$1") : json;

    // An even number of backslashes in front means the text really says "\u0000" and is left alone.
    [GeneratedRegex(@"(?<!\\)((?:\\\\)*)\\u0000")]
    private static partial Regex EscapedNull();
}
