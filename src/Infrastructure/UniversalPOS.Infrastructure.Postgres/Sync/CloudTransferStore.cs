using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>
/// sync.transfer_events (Sprint 13). Every write takes a lock per business first, so sequence numbers become visible in order
/// and a device that asks for "everything after N" can't miss one that was still being saved.
/// </summary>
internal sealed class CloudTransferStore(CloudDbContext db) : ICloudTransferStore
{
    public async Task<CloudTransferHeader?> HeaderAsync(Guid tenantId, Guid transferId, CancellationToken cancellationToken = default) =>
        await db.TransferEvents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == transferId && x.Kind == StockTransferApplier.SentKind)
            .Select(x => new CloudTransferHeader(x.TransferId, x.FromBranchId, x.ToBranchId, x.DeviceId))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AppendAsync(CloudTransferEvent row, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, row.TenantId, cancellationToken);
        await InsertAsync(db, row, cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MasterChange>> AfterAsync(Guid tenantId, Guid branchId, long after, int max,
        CancellationToken cancellationToken = default) =>
        await db.TransferEvents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && (x.FromBranchId == branchId || x.ToBranchId == branchId) && x.Seq > after)
            .OrderBy(x => x.Seq)
            .Take(max)
            .Select(x => new MasterChange(x.Seq, x.Kind, x.Id, 1, x.Payload))
            .ToListAsync(cancellationToken);

    public async Task<CancelGrant> CancelAsync(CloudTransferEvent cancellation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, cancellation.TenantId, cancellationToken);
        var known = await db.TransferEvents.AsNoTracking()
            .Where(x => x.TenantId == cancellation.TenantId && x.TransferId == cancellation.TransferId && x.EntryType != null)
            .OrderBy(x => x.Seq)
            .Select(x => new { x.Id, x.EntryType })
            .ToListAsync(cancellationToken);
        if (known.FirstOrDefault(k => k.EntryType == nameof(StockTransferEntryType.Cancellation)) is { } earlier)
        {
            return new CancelGrant(false, earlier.Id);
        }

        // A receipt can be in the inbox a moment before it is filed here.
        if (known.Count > 0 || await IsWaitingAsync(db, cancellation.TenantId, cancellation.TransferId, cancellationToken))
        {
            return new CancelGrant(true, Guid.Empty);
        }

        await InsertAsync(db, cancellation, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new CancelGrant(false, cancellation.Id);
    }

    /// <summary>A device uploaded something about the transfer that is not filed yet.</summary>
    internal static Task<bool> IsWaitingAsync(CloudDbContext db, Guid tenantId, Guid transferId, CancellationToken ct) =>
        db.SyncInbox.AsNoTracking().AnyAsync(x => x.TenantId == tenantId && x.AggregateId == transferId && x.EventType == StockTransferEvents.Entry
            && x.ProcessingStatus == CloudInboxProcessing.Pending, ct);

    internal static Task<int> LockAsync(CloudDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"transfer:" + tenantId}, 0))", ct);

    internal static Task<int> InsertAsync(CloudDbContext db, CloudTransferEvent r, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.transfer_events (id, transfer_id, tenant_id, from_branch_id, to_branch_id, kind, entry_type, device_id, payload, occurred_at,
                received_at)
            VALUES ({r.Id}, {r.TransferId}, {r.TenantId}, {r.FromBranchId}, {r.ToBranchId}, {r.Kind}, {r.EntryType}, {r.DeviceId},
                    {r.PayloadJson}::jsonb, {r.OccurredAt}, {r.ReceivedAt})
            ON CONFLICT (tenant_id, id) DO NOTHING
            """, ct);
}
