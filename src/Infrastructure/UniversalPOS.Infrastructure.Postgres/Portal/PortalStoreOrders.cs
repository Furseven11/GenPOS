using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.StoreOrders;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

internal sealed class PortalStoreOrders(CloudDbContext db) : IPortalStoreOrders
{
    public async Task<IReadOnlyDictionary<Guid, (StoreOrderSettings Settings, long RowVersion)>> SettingsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await db.StoreOrderBranches.AsNoTracking().Where(s => s.TenantId == tenantId).ToListAsync(cancellationToken))
            .ToDictionary(s => s.BranchId, s => (CloudStoreOrders.Settings(s), s.RowVersion));

    public async Task<IReadOnlyDictionary<Guid, string?>> AddressesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Branches.AsNoTracking().Where(b => b.TenantId == tenantId).ToDictionaryAsync(b => b.Id, b => b.Address, cancellationToken);

    public async Task<IReadOnlyList<PortalPoster>> PostersAsync(Guid tenantId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        var counts = await db.StoreOrderLinks.AsNoTracking().Where(l => l.TenantId == tenantId && l.CreatedAt >= since).GroupBy(l => l.PosterId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        return (await db.StoreOrderPosters.AsNoTracking().Where(p => p.TenantId == tenantId).OrderBy(p => p.CreatedAt).ToListAsync(cancellationToken))
            .ConvertAll(p => new PortalPoster(p.Id, p.BranchId, p.Name, p.Code, p.Enabled, counts.GetValueOrDefault(p.Id)));
    }

    public async Task<bool> SaveAsync(Guid tenantId, Guid userId, Guid branchId, long rowVersion, StoreOrderSettings settings, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var saved = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO sync.order_branches AS b (tenant_id, branch_id, enabled, listed, counter_id, opens_at, closes_at, hold_minutes, answer_minutes, max_waiting, phone, email,
                    row_version, updated_at, updated_by)
                SELECT {tenantId}, {branchId}, {settings.Enabled}, {settings.Listed}, {settings.CounterId}, {settings.OpensAt}, {settings.ClosesAt}, {settings.HoldMinutes},
                    {settings.AnswerMinutes}, {settings.MaxWaiting}, {settings.Phone}, {settings.Email}, {rowVersion + 1}, {now}, {userId}
                WHERE {rowVersion} = 0 OR EXISTS (SELECT 1 FROM sync.order_branches WHERE tenant_id = {tenantId} AND branch_id = {branchId})
                ON CONFLICT (tenant_id, branch_id) DO UPDATE SET enabled = excluded.enabled, listed = excluded.listed, counter_id = excluded.counter_id,
                    opens_at = excluded.opens_at, closes_at = excluded.closes_at, hold_minutes = excluded.hold_minutes, answer_minutes = excluded.answer_minutes,
                    max_waiting = excluded.max_waiting, phone = excluded.phone, email = excluded.email, row_version = excluded.row_version, updated_at = excluded.updated_at,
                    updated_by = excluded.updated_by
                WHERE b.row_version = {rowVersion}
            """, cancellationToken);
        await PortalChanges.NotifyAsync(db, tenantId, branchId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return saved == 1;
    }

    public async Task AddPosterAsync(Guid tenantId, Guid userId, Guid id, Guid branchId, string name, string code, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        db.StoreOrderPosters.Add(new StoreOrderPosterRecord
        {
            Id = id, TenantId = tenantId, BranchId = branchId, Name = name, Code = code, Enabled = true, CreatedAt = now, CreatedBy = userId,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task SwitchPosterAsync(Guid tenantId, Guid id, bool enabled, CancellationToken cancellationToken = default) =>
        db.StoreOrderPosters.Where(p => p.TenantId == tenantId && p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Enabled, enabled), cancellationToken);
}
