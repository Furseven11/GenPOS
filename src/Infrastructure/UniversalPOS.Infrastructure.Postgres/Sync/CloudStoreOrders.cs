using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Contracts.StoreOrders;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Domain.StoreOrders;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>Posters, branches and order links of QR orders (docs/SPRINT-48.md). The two searches by a secret go through functions that give out one row.</summary>
internal sealed class CloudStoreOrders(CloudDbContext db) : ICloudStoreOrders
{
    private sealed record PosterRow(Guid Id, Guid TenantId, Guid BranchId, string Name, bool Enabled);

    private sealed record LinkRow(Guid TenantId, Guid DeviceId);

    public async Task<StoreOrderPoster?> FindPosterAsync(string code, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<PosterRow>($"SELECT id, tenant_id, branch_id, name, enabled FROM sync.find_order_poster({code})").ToListAsync(cancellationToken))
            .Select(r => new StoreOrderPoster(r.Id, r.TenantId, r.BranchId, r.Name, r.Enabled)).FirstOrDefault();

    public async Task<StoreOrderStore> StoreAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var name = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Name).FirstOrDefaultAsync(cancellationToken) ?? "Store";
        var rows = await (from s in db.StoreOrderBranches.AsNoTracking()
            join b in db.Branches.AsNoTracking() on s.BranchId equals b.Id
            where s.TenantId == tenantId && b.TenantId == tenantId && s.Enabled && s.CounterId != null && b.Status == BranchStatus.Active
            orderby b.Name
            select new { Settings = s, b.Id, b.Name, b.Address, b.TimeZone }).ToListAsync(cancellationToken);
        return new StoreOrderStore(name, rows.ConvertAll(r => new StoreOrderBranch(r.Id, r.Name, r.Address, r.TimeZone, Settings(r.Settings))));
    }

    public async Task AddLinkAsync(StoreOrderPoster poster, Guid branchId, Guid deviceId, string link, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(poster);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO sync.order_links (hash, tenant_id, branch_id, device_id, poster_id, created_at, expires_at)
                VALUES ({OrderLinkCode.Hash(link)}, {poster.TenantId}, {branchId}, {deviceId}, {poster.Id}, {now}, {now + ICloudStoreOrders.LinkWorksFor})
                ON CONFLICT (hash) DO NOTHING
            """, cancellationToken);
        var old = now - ICloudStoreOrders.CountedFor;
        await db.StoreOrderLinks.Where(l => l.TenantId == poster.TenantId && l.CreatedAt < old).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<StoreOrderLink?> FindLinkAsync(string link, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<LinkRow>($"SELECT tenant_id, device_id FROM sync.find_order_link({OrderLinkCode.Hash(link)}, {now})").ToListAsync(cancellationToken))
            .Select(r => new StoreOrderLink(r.TenantId, r.DeviceId)).FirstOrDefault();

    public async Task SetHoldsAsync(Guid tenantId, Guid branchId, Guid deviceId, IReadOnlyList<StoreHoldDto> holds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(holds);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await CloudStockHolds.LockAsync(db, tenantId, cancellationToken);
        await db.StoreOrderHolds.Where(h => h.TenantId == tenantId && h.DeviceId == deviceId).ExecuteDeleteAsync(cancellationToken);
        db.StoreOrderHolds.AddRange(holds.Select(h => new StoreOrderHoldRecord
        {
            TenantId = tenantId, BranchId = branchId, DeviceId = deviceId, OrderId = h.OrderId, ProductId = h.ProductId, Area = Enum.Parse<BusinessArea>(h.Area),
            Quantity = h.Quantity, ExpiresAt = h.Until.ToUniversalTime(),
        }));
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    /// <summary>What every counter of the branch is told with its stock.</summary>
    internal static async Task<(StoreOrderRulesDto Rules, IReadOnlyList<StoreHoldDto> Held)> ForCountersAsync(CloudDbContext db, Guid tenantId, Guid branchId,
        DateTimeOffset now, CancellationToken ct)
    {
        var s = await db.StoreOrderBranches.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.BranchId == branchId, ct);
        var settings = s is null ? StoreOrderSettings.Default : Settings(s);
        var held = await db.StoreOrderHolds.AsNoTracking().Where(h => h.TenantId == tenantId && h.BranchId == branchId && h.ExpiresAt > now).ToListAsync(ct);
        return (new StoreOrderRulesDto(settings.Enabled ? settings.CounterId : null, settings.OpensAt, settings.ClosesAt, settings.HoldMinutes, settings.AnswerMinutes,
            settings.MaxWaiting), held.ConvertAll(h => new StoreHoldDto(h.OrderId, h.ProductId, h.Area.ToString(), h.Quantity, h.ExpiresAt)));
    }

    internal static StoreOrderSettings Settings(StoreOrderBranchRecord s) => new(s.Enabled, s.Listed, s.CounterId, s.OpensAt, s.ClosesAt, s.HoldMinutes, s.AnswerMinutes,
        s.MaxWaiting, s.Phone, s.Email);
}
