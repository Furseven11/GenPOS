using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>
/// reporting.stock_movements, stock_balances and stock_levels as a download (docs/SPRINT-20.md). Rows get their sequence number under
/// a lock per business (reporting.file_stock_movement), so everything up to the newest number seen here is complete.
/// </summary>
internal sealed class CloudStockLog(CloudDbContext db) : ICloudStockLog
{
    public async Task<StockPullResponse> AfterAsync(Guid tenantId, Guid branchId, long after, int max, CancellationToken cancellationToken = default)
    {
        var top = await TopAsync(tenantId, branchId, cancellationToken);
        if (top <= after)
        {
            return new StockPullResponse(after, false, [], [], [], await CloudStockHolds.RulesAsync(db, tenantId, branchId, cancellationToken));
        }

        var rows = await db.StockMovements.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.BranchId == branchId && m.Seq > after && m.Seq <= top)
            .OrderBy(m => m.Seq)
            .Take(max + 1)
            .ToListAsync(cancellationToken);
        var page = rows.Take(max).ToList();
        var more = rows.Count > max;
        var cursor = more ? page[^1].Seq : top;
        var products = page.Select(m => m.ProductId).Distinct().ToList();
        var costs = products.Count == 0 ? [] : await db.StockBalances.AsNoTracking()
            .Where(b => b.TenantId == tenantId && b.BranchId == branchId && products.Contains(b.ProductId))
            .Select(b => new StockCostDto(b.ProductId, b.AverageCost)).ToListAsync(cancellationToken);
        var levels = await db.StockLevels.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.BranchId == branchId && l.Seq > after && l.Seq <= cursor)
            .OrderBy(l => l.Seq)
            .Select(l => new StockLevelDto(l.ProductId, l.ReorderLevel)).ToListAsync(cancellationToken);

        // Every movement comes from an upload that names its device and user; the store stands in should one ever be missing.
        return new StockPullResponse(cursor, more, page.Select(m => new StockMovementDto(m.Seq, m.Id, m.ProductId, m.DeviceId ?? branchId, m.UserId ?? branchId,
            m.Type, m.QuantityDelta, m.UnitId, m.QuantityEntered, m.UnitCost, m.DocumentId, m.Reason, m.ReversalOfId, m.OccurredAt)).ToList(), costs, levels,
            await CloudStockHolds.RulesAsync(db, tenantId, branchId, cancellationToken));
    }

    public async Task<StockTotalsResponse> TotalsAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default)
    {
        // One snapshot, so the totals belong to the number.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var top = await TopAsync(tenantId, branchId, cancellationToken);
        var totals = await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.BranchId == branchId)
            .Select(b => new StockTotalDto(b.ProductId, b.OnHand, b.MovementCount, b.AverageCost)).ToListAsync(cancellationToken);
        return new StockTotalsResponse(top, totals);
    }

    public async Task<IReadOnlyList<StoreTillDto>> OtherTillsAsync(Guid tenantId, Guid branchId, Guid deviceId, CancellationToken cancellationToken = default) =>
        await (from d in db.Devices.AsNoTracking()
            join c in db.DeviceCredentials.AsNoTracking() on d.Id equals c.DeviceId
            where d.TenantId == tenantId && d.BranchId == branchId && d.Id != deviceId && c.Status == DeviceCredentialStatus.Active
            orderby d.DeviceName
            select new StoreTillDto(d.Id, d.DeviceName, d.AppVersion, d.LastSeenAt)).ToListAsync(cancellationToken);

    private async Task<long> TopAsync(Guid tenantId, Guid branchId, CancellationToken ct) =>
        (await db.Database.SqlQuery<long>($"""
            SELECT GREATEST(
                (SELECT COALESCE(MAX(seq), 0) FROM reporting.stock_movements WHERE tenant_id = {tenantId} AND branch_id = {branchId}),
                (SELECT COALESCE(MAX(seq), 0) FROM reporting.stock_levels WHERE tenant_id = {tenantId} AND branch_id = {branchId})) AS "Value"
            """).ToListAsync(ct))[0];
}
