using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Transfers made, received and settled on the portal (docs/SPRINT-37.md).</summary>
internal sealed class PortalTransferStore(CloudDbContext db) : IPortalTransferStore
{
    public async Task<IReadOnlyList<PortalTransferEvent>> LogAsync(Guid tenantId, Guid transferId, CancellationToken cancellationToken = default) =>
        await db.TransferEvents.AsNoTracking().Where(x => x.TenantId == tenantId && x.TransferId == transferId).OrderBy(x => x.Seq)
            .Select(x => new PortalTransferEvent(x.Seq, x.TransferId, x.Kind, x.Payload)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Service), PortalOnHand>> OnHandAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default) =>
        await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.BranchId == storeId)
            .ToDictionaryAsync(b => (b.ProductId, b.Area), b => new PortalOnHand(b.OnHand, b.AverageCost), cancellationToken);

    public async Task<bool> SaveAsync(Guid tenantId, Guid transferId, Guid eventId, Guid stockStoreId, Func<PortalTransferState, PortalTransferStep> decide,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decide);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        // First the stock, then the transfers, then the serial numbers. Nothing else holds more than one, so two programs can't wait for each other.
        await PortalSupplierStore.LockAsync(db, tenantId, cancellationToken);
        await CloudTransferStore.LockAsync(db, tenantId, cancellationToken);
        if (await db.TransferEvents.AsNoTracking().AnyAsync(x => x.TenantId == tenantId && x.Id == eventId, cancellationToken))
        {
            return false;
        }

        var step = decide(new PortalTransferState(
            await LogAsync(tenantId, transferId, cancellationToken),
            await CloudTransferStore.IsWaitingAsync(db, tenantId, transferId, cancellationToken),
            await db.TransferEvents.CountAsync(x => x.TenantId == tenantId && x.Kind == StockTransferApplier.SentKind && x.DeviceId == x.FromBranchId, cancellationToken),
            await OnHandAsync(tenantId, stockStoreId, cancellationToken)));
        await CloudTransferStore.InsertAsync(db, step.Event, cancellationToken);
        foreach (var m in step.Movements)
        {
            // No device and no till user, like every stock change made on the portal.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT reporting.file_stock_movement({m.Id}, {tenantId}, {stockStoreId}, {m.ProductId}, {m.Type.ToString()}, {m.QuantityDelta.Value},
                    {m.UnitCost.Amount}, {m.OccurredAt}, {(Guid?)null}::uuid, {(Guid?)null}::uuid, {m.UnitId}, {m.QuantityEntered.Value}, {transferId},
                    {(string?)null}::text, {(Guid?)null}::uuid, {(int)m.Area})
                """, cancellationToken);
        }

        await PortalSerialStore.WriteAsync(db, tenantId, step.Units, step.Event.OccurredAt, cancellationToken);
        if (step.Movements.Count > 0)
        {
            await PortalChanges.NotifyAsync(db, tenantId, stockStoreId, cancellationToken);
        }

        await PortalChanges.NotifyAsync(db, tenantId, null, cancellationToken); // the transfer itself, for both branches
        await tx.CommitAsync(cancellationToken);
        return true;
    }
}
