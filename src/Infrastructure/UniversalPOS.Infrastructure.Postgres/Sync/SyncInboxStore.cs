using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>
/// Idempotent insert: <c>ON CONFLICT (event_id) DO NOTHING</c> is race-safe even when the same batch
/// arrives twice concurrently. All values are passed as parameters (interpolated SQL is parameterised).
/// </summary>
internal sealed class SyncInboxStore(CloudDbContext db) : ISyncInboxStore
{
    public async Task<bool> TryAddAsync(InboxEvent e, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(e);
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.sync_inbox
                (id, event_id, tenant_id, branch_id, source_device_id, batch_id, event_type, aggregate_type, aggregate_id,
                 schema_version, payload, occurred_at, received_at, processing_status)
            VALUES
                ({e.Id}, {e.EventId}, {e.TenantId}, {e.BranchId}, {e.SourceDeviceId}, {e.BatchId}, {e.EventType}, {e.AggregateType},
                 {e.AggregateId}, {e.SchemaVersion}, CAST({e.PayloadJson} AS jsonb), {e.OccurredAt}, {e.ReceivedAt}, 'pending')
            ON CONFLICT (event_id) DO NOTHING
            """, cancellationToken);
        return rows == 1;
    }
}
