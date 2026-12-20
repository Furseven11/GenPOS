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
        return Task.FromResult(eventId);
    }
}

internal sealed class OutboxQueries(LocalDbContext db) : IOutboxQueries
{
    public Task<int> CountPendingAsync(CancellationToken cancellationToken = default) =>
        db.SyncOutbox.AsNoTracking().CountAsync(o => o.SyncStatus != OutboxStatus.Acked, cancellationToken);
}
