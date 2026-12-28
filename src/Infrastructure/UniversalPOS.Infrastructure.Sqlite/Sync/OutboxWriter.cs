using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Sync;

/// <summary>
/// Adds the outbox row to the same <see cref="LocalDbContext"/> as the business change, so both are
/// saved by the same SaveChanges inside the same transaction.
/// </summary>
internal sealed class OutboxWriter(LocalDbContext db, IIdGenerator ids, IClock clock) : IOutboxWriter
{
    internal static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    public Task<Guid> EnqueueAsync<TPayload>(
        string eventType,
        string aggregateType,
        Guid aggregateId,
        TPayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(aggregateType);
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Outbox writes must happen inside IUnitOfWork.ExecuteAsync.");
        }

        var eventId = ids.NewId();
        db.SyncOutbox.Add(new OutboxMessage
        {
            Id = ids.NewId(),
            EventId = eventId,
            EventType = eventType,
            AggregateType = aggregateType,
            AggregateId = aggregateId,
            SchemaVersion = 1,
            Payload = JsonSerializer.Serialize(payload, PayloadJson),
            OccurredAt = clock.UtcNow,
            SyncStatus = OutboxStatus.Pending,
        });
        db.HasNewOutboxRows = true;
        return Task.FromResult(eventId);
    }
}

internal sealed class OutboxQueries(LocalDbContext db) : IOutboxQueries
{
    public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) =>
        db.SyncOutbox.AsNoTracking().CountAsync(o => o.SyncStatus != OutboxStatus.Acked, cancellationToken);

    public Task<bool> WasTriedAsync(string eventType, Guid aggregateId, CancellationToken cancellationToken = default) =>
        db.SyncOutbox.AsNoTracking().AnyAsync(o => o.AggregateId == aggregateId && o.EventType == eventType
            && (o.SyncStatus != OutboxStatus.Pending || o.RetryCount > 0), cancellationToken);
}

/// <summary>
/// Device side of the upload (Sprint 10): reads <c>sync_outbox</c> oldest first and records the server's answers.
/// Each call saves at once in its own short write; rows are never deleted.
/// </summary>
internal sealed class OutboxSender(LocalDbContext db) : IOutboxSender
{
    private const int MaxErrorLength = 500;

    public async Task<IReadOnlyList<OutboxItem>> NextBatchAsync(int max, CancellationToken cancellationToken = default) =>
        await db.SyncOutbox.AsNoTracking()
            .Where(o => o.SyncStatus == OutboxStatus.Pending || o.SyncStatus == OutboxStatus.Sending)
            .OrderBy(o => o.OccurredAt).ThenBy(o => o.Id)
            .Take(Math.Clamp(max, 1, 500))
            .Select(o => new OutboxItem(o.EventId, o.EventType, o.AggregateType, o.AggregateId, o.SchemaVersion, o.Payload, o.OccurredAt,
                o.RetryCount, o.NextAttemptAt))
            .ToListAsync(cancellationToken);

    public async Task MarkAckedAsync(IReadOnlyCollection<Guid> eventIds, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        if (eventIds.Count == 0)
        {
            return;
        }

        var ids = eventIds.ToList();
        await db.SyncOutbox.Where(o => ids.Contains(o.EventId))
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.SyncStatus, OutboxStatus.Acked)
                .SetProperty(o => o.AckedAt, at)
                .SetProperty(o => o.LastError, (string?)null)
                .SetProperty(o => o.NextAttemptAt, (DateTimeOffset?)null), cancellationToken);
    }

    public Task MarkRejectedAsync(Guid eventId, string error, CancellationToken cancellationToken = default) =>
        db.SyncOutbox.Where(o => o.EventId == eventId)
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.SyncStatus, OutboxStatus.Rejected)
                .SetProperty(o => o.LastError, Trim(error)), cancellationToken);

    public async Task MarkFailedAsync(IReadOnlyCollection<Guid> eventIds, string error, DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken = default)
    {
        if (eventIds.Count == 0)
        {
            return;
        }

        var ids = eventIds.ToList();
        await db.SyncOutbox.Where(o => ids.Contains(o.EventId))
            .ExecuteUpdateAsync(u => u
                .SetProperty(o => o.RetryCount, o => o.RetryCount + 1)
                .SetProperty(o => o.LastError, Trim(error))
                .SetProperty(o => o.NextAttemptAt, nextAttemptAt), cancellationToken);
    }

    public async Task<OutboxSummary> SummaryAsync(CancellationToken cancellationToken = default)
    {
        var open = db.SyncOutbox.AsNoTracking().Where(o => o.SyncStatus == OutboxStatus.Pending || o.SyncStatus == OutboxStatus.Sending);
        var pending = await open.CountAsync(cancellationToken);
        var oldest = pending == 0 ? null : await open.OrderBy(o => o.OccurredAt).Select(o => (DateTimeOffset?)o.OccurredAt).FirstOrDefaultAsync(cancellationToken);
        var rejected = db.SyncOutbox.AsNoTracking().Where(o => o.SyncStatus == OutboxStatus.Rejected);
        var rejectedCount = await rejected.CountAsync(cancellationToken);
        var lastReject = rejectedCount == 0 ? null : await rejected.OrderByDescending(o => o.OccurredAt).Select(o => o.LastError).FirstOrDefaultAsync(cancellationToken);
        return new OutboxSummary(pending, rejectedCount, oldest, lastReject);
    }

    private static string Trim(string error) => error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];
}
