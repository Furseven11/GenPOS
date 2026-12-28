using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>
/// The last-piece decision (docs/SPRINT-21.md). Takes the same lock per business as the filing of stock changes, so the stock, what was
/// filed and what other tills hold are one consistent picture, and questions are answered one after the other.
/// </summary>
internal sealed class CloudStockHolds(CloudDbContext db) : ICloudStockHolds
{
    public async Task<StockHoldResponse> HoldAsync(Guid tenantId, Guid branchId, Guid deviceId, StockHoldRequest request, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('stock:' || {tenantId.ToString()}, 0))", cancellationToken);

        var store = db.StockHolds.Where(h => h.TenantId == tenantId && h.BranchId == branchId);
        await store.Where(h => h.DeviceId == deviceId || h.ExpiresAt <= now
            || db.StockMovements.Any(m => m.TenantId == tenantId && m.Id == h.MovementId)).ExecuteDeleteAsync(cancellationToken);

        var soldIds = request.Sold.Select(s => s.MovementId).ToList();
        var filed = soldIds.Count == 0 ? [] : await db.StockMovements.AsNoTracking().Where(m => m.TenantId == tenantId && soldIds.Contains(m.Id))
            .Select(m => m.Id).ToListAsync(cancellationToken);
        var waiting = request.Sold.Where(s => !filed.Contains(s.MovementId)).ToList();

        var products = request.Items.Select(i => i.ProductId).ToList();
        var stock = products.Count == 0 ? [] : await db.StockBalances.AsNoTracking()
            .Where(b => b.TenantId == tenantId && b.BranchId == branchId && products.Contains(b.ProductId))
            .ToDictionaryAsync(b => b.ProductId, b => b.OnHand, cancellationToken);
        var others = products.Count == 0 ? [] : await (from h in store.AsNoTracking()
            where products.Contains(h.ProductId)
            join d in db.Devices.AsNoTracking() on h.DeviceId equals d.Id
            orderby d.DeviceName
            select new { h.ProductId, h.MovementId, h.Quantity, d.DeviceName }).ToListAsync(cancellationToken);

        var answers = new List<StockHoldAnswer>();
        foreach (var item in request.Items.Where(i => stock.ContainsKey(i.ProductId)))
        {
            var held = others.Where(o => o.ProductId == item.ProductId).ToList();
            var available = stock[item.ProductId] - held.Sum(o => o.Quantity) - waiting.Where(s => s.ProductId == item.ProductId).Sum(s => s.Quantity);
            var inCarts = held.Where(o => o.MovementId == Guid.Empty).ToList();
            answers.Add(new StockHoldAnswer(item.ProductId, available, inCarts.Sum(o => o.Quantity), inCarts.FirstOrDefault()?.DeviceName));
            if (Math.Min(item.Quantity, available) is > 0 and var mine)
            {
                db.StockHolds.Add(New(item.ProductId, Guid.Empty, mine, now + ICloudStockHolds.CartTime));
            }
        }

        foreach (var sold in waiting)
        {
            db.StockHolds.Add(New(sold.ProductId, sold.MovementId, sold.Quantity, now + ICloudStockHolds.SoldTime));
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return new StockHoldResponse(answers, filed);

        CloudStockHoldRecord New(Guid product, Guid movement, decimal quantity, DateTimeOffset until) => new()
        {
            TenantId = tenantId, BranchId = branchId, DeviceId = deviceId, ProductId = product, MovementId = movement, Quantity = quantity, ExpiresAt = until,
        };
    }

    public async Task<LastPieceRules> SetRulesAsync(Guid tenantId, Guid branchId, Guid deviceId, SetLastPieceRulesRequest request, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO sync.stock_rules (tenant_id, branch_id, last_piece_on, almost_out, offline_needs_manager, updated_by, updated_by_device, updated_at)
                VALUES ({tenantId}, {branchId}, {request.Enabled}, {request.AlmostOut}, {request.OfflineNeedsManager}, {request.UserId}, {deviceId}, {now})
                ON CONFLICT (tenant_id, branch_id) DO UPDATE SET last_piece_on = excluded.last_piece_on, almost_out = excluded.almost_out,
                    offline_needs_manager = excluded.offline_needs_manager, updated_by = excluded.updated_by, updated_by_device = excluded.updated_by_device,
                    updated_at = excluded.updated_at
            """, cancellationToken);
        return await RulesAsync(db, tenantId, branchId, cancellationToken);
    }

    public static async Task<LastPieceRules> RulesAsync(CloudDbContext db, Guid tenantId, Guid branchId, CancellationToken ct) =>
        await db.StockRules.AsNoTracking().Where(r => r.TenantId == tenantId && r.BranchId == branchId)
            .Select(r => new LastPieceRules(r.LastPieceOn, r.AlmostOut, r.OfflineNeedsManager)).FirstOrDefaultAsync(ct) ?? LastPieceRules.Off;
}
