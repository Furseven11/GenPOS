using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

internal sealed class PortalDraftStore(CloudDbContext db) : IPortalDraftStore
{
    /// <summary>A keep that was still on its way when the delivery was received would bring it back, so received ones never show.</summary>
    private IQueryable<CloudDeliveryDraftRecord> Open(Guid tenantId) => db.DeliveryDrafts.AsNoTracking()
        .Where(d => d.TenantId == tenantId && !db.PortalStockDocuments.Any(p => p.TenantId == tenantId && p.Id == d.Id));

    public async Task<IReadOnlyList<PortalDeliveryDraft>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await Open(tenantId).OrderByDescending(d => d.KeptAt).ToListAsync(cancellationToken)).Select(Map).ToList();

    public async Task<PortalDeliveryDraft?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        await Open(tenantId).FirstOrDefaultAsync(d => d.Id == id, cancellationToken) is { } found ? Map(found) : null;

    private static PortalDeliveryDraft Map(CloudDeliveryDraftRecord d) =>
        new(d.Id, d.PageId, d.KeptAt, d.Items, JsonSerializer.Deserialize<PortalDraftContent>(d.Content)!);

    public async Task<bool> KeepAsync(Guid tenantId, Guid userId, PortalDeliveryDraft draft, Guid? basis, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.delivery_drafts AS d (tenant_id, id, page_id, items, content, kept_at, kept_by)
                VALUES ({tenantId}, {draft.Id}, {draft.Page}, {draft.Items}, {JsonSerializer.Serialize(draft.Content)}::jsonb, {draft.KeptAt}, {userId})
                ON CONFLICT (tenant_id, id) DO UPDATE SET page_id = excluded.page_id, items = excluded.items, content = excluded.content,
                    kept_at = excluded.kept_at, kept_by = excluded.kept_by
                WHERE d.page_id = excluded.page_id OR d.page_id = {basis}::uuid
            """, cancellationToken) == 1;
    }

    public Task DropAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        db.DeliveryDrafts.Where(d => d.TenantId == tenantId && d.Id == id).ExecuteDeleteAsync(cancellationToken);
}
