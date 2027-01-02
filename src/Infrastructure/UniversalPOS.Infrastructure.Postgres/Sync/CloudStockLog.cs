using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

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
        var (orders, held) = await CloudStoreOrders.ForCountersAsync(db, tenantId, branchId, DateTimeOffset.UtcNow, cancellationToken);
        var days = await CloudExpiries.DaysAsync(db, tenantId, branchId, cancellationToken);
        if (top <= after)
        {
            return new StockPullResponse(after, false, [], [], [], await CloudStockHolds.RulesAsync(db, tenantId, branchId, cancellationToken), Orders: orders, Held: held, ExpiryDays: days);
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
        var balances = products.Count == 0 ? [] : await db.StockBalances.AsNoTracking()
            .Where(b => b.TenantId == tenantId && b.BranchId == branchId && products.Contains(b.ProductId)).ToListAsync(cancellationToken);
        var levels = await db.StockLevels.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.BranchId == branchId && l.Seq > after && l.Seq <= cursor)
            .OrderBy(l => l.Seq)
            .Select(l => new { l.ProductId, l.ReorderLevel, l.Area }).ToListAsync(cancellationToken);

        var expiries = await db.StockExpiries.AsNoTracking().Where(x => x.TenantId == tenantId && x.BranchId == branchId && x.Seq > after && x.Seq <= cursor)
            .OrderBy(x => x.Seq).ToListAsync(cancellationToken);

        var deliveries = await (from x in db.Deliveries.AsNoTracking()
                                where x.TenantId == tenantId && x.BranchId == branchId && x.Seq > after && x.Seq <= cursor
                                join d in db.Devices.AsNoTracking() on x.DeviceId equals d.Id into ds
                                from d in ds.DefaultIfEmpty()
                                orderby x.Seq
                                select new StockDeliveryDto(x.Id, x.DeviceId, d == null ? null : d.DeviceName, x.Number, x.Supplier, x.SupplierId, x.Reference, x.Notes,
                                    x.Area.ToString(), x.ReceivedAt, x.CancelledAt, x.Total, x.Owed, x.DueDate)).ToListAsync(cancellationToken);

        // Every movement comes from an upload that names its device and user; the store stands in should one ever be missing.
        return new StockPullResponse(cursor, more, page.Select(m => new StockMovementDto(m.Seq, m.Id, m.ProductId, m.DeviceId ?? branchId, m.UserId ?? branchId,
            m.Type, m.QuantityDelta, m.UnitId, m.QuantityEntered, m.UnitCost, m.DocumentId, m.Reason, m.ReversalOfId, m.OccurredAt, m.Area.ToString())).ToList(),
            balances.GroupBy(b => b.ProductId).Select(g => new StockCostDto(g.Key, CostOf(g.ToList()))).ToList(),
            levels.GroupBy(l => l.ProductId).Select(g => new StockLevelDto(g.Key, g.MinBy(l => l.Area)!.ReorderLevel)).ToList(),
            await CloudStockHolds.RulesAsync(db, tenantId, branchId, cancellationToken),
            balances.ConvertAll(b => new StockCostDto(b.ProductId, b.AverageCost, b.Area.ToString())),
            levels.ConvertAll(l => new StockLevelDto(l.ProductId, l.ReorderLevel, l.Area.ToString())), orders, held,
            expiries.ConvertAll(x => new StockExpiryDto(x.Id, x.ProductId, x.Area.ToString(), x.ExpiresOn, x.Quantity, x.MovementId, x.DocumentId, x.CreatedAt, x.ClosedAt)), days,
            deliveries);
    }

    /// <summary>One cost of a product for an app that knows one stock per branch: the average over what its services hold.</summary>
    private static decimal CostOf(IReadOnlyCollection<CloudStockBalanceRecord> services)
    {
        var held = services.Where(b => b.OnHand > 0).ToList();
        return services.Count == 1 || held.Count == 0
            ? services.OrderByDescending(b => b.AverageCost).First().AverageCost
            : Math.Round(held.Sum(b => b.OnHand * b.AverageCost) / held.Sum(b => b.OnHand), 4, MidpointRounding.AwayFromZero);
    }

    public async Task<StockTotalsResponse> TotalsAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default)
    {
        // One snapshot, so the totals belong to the number.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var top = await TopAsync(tenantId, branchId, cancellationToken);
        var balances = await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.BranchId == branchId).ToListAsync(cancellationToken);
        return new StockTotalsResponse(top,
            balances.GroupBy(b => b.ProductId).Select(g => new StockTotalDto(g.Key, g.Sum(b => b.OnHand), g.Sum(b => b.MovementCount), CostOf(g.ToList()))).ToList(),
            balances.ConvertAll(b => new StockTotalDto(b.ProductId, b.OnHand, b.MovementCount, b.AverageCost, b.Area.ToString())));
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
                (SELECT COALESCE(MAX(seq), 0) FROM reporting.stock_expiries WHERE tenant_id = {tenantId} AND branch_id = {branchId}),
                (SELECT COALESCE(MAX(seq), 0) FROM reporting.deliveries WHERE tenant_id = {tenantId} AND branch_id = {branchId}),
                (SELECT COALESCE(MAX(seq), 0) FROM reporting.stock_levels WHERE tenant_id = {tenantId} AND branch_id = {branchId})) AS "Value"
            """).ToListAsync(ct))[0];
}
