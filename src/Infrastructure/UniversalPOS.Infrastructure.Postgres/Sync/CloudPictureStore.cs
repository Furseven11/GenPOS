using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

internal sealed class CloudPictureStore(CloudDbContext db) : ICloudPictureStore
{
    public async Task<IReadOnlyList<(long Seq, PictureChange Change)>> AfterAsync(Guid tenantId, long after, int max, CancellationToken cancellationToken = default) =>
        (await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && m.Kind == ProductPictures.Kind && m.Seq > after)
            .OrderBy(m => m.Seq).Take(max).Select(m => new { m.Seq, m.Id, m.Payload }).ToListAsync(cancellationToken))
        .ConvertAll(m => (m.Seq, new PictureChange(m.Id, HashIn(m.Payload))));

    public async Task<IReadOnlyDictionary<Guid, string>> CurrentAsync(Guid tenantId, IReadOnlyCollection<Guid> products, CancellationToken cancellationToken = default)
    {
        if (products.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var rows = await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && m.Kind == ProductPictures.Kind && products.Contains(m.Id))
            .Select(m => new { m.Id, m.Payload }).ToListAsync(cancellationToken);
        return rows.Select(r => (r.Id, Hash: HashIn(r.Payload))).Where(r => r.Hash is not null).ToDictionary(r => r.Id, r => r.Hash!);
    }

    public async Task<ILookup<PictureKey, Guid>> HoldersAsync(Guid tenantId, IReadOnlyCollection<PictureKey> pictures, CancellationToken cancellationToken = default)
    {
        var products = pictures.Select(p => p.ProductId).Distinct().ToList();
        var rows = await db.PictureHolders.AsNoTracking().Where(h => h.TenantId == tenantId && products.Contains(h.ProductId)).ToListAsync(cancellationToken);
        return rows.ToLookup(h => new PictureKey(h.ProductId, h.Hash), h => h.DeviceId);
    }

    public async Task AddHolderAsync(Guid tenantId, Guid deviceId, IReadOnlyCollection<PictureKey> pictures, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        // A device has one picture of a product; the last in the list counts.
        var latest = pictures.GroupBy(p => p.ProductId).Select(g => g.Last()).ToList();
        if (latest.Count == 0)
        {
            return;
        }

        var products = latest.Select(p => p.ProductId).ToArray();
        var hashes = latest.Select(p => p.Hash).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.picture_holders (tenant_id, product_id, device_id, hash, at)
                SELECT {tenantId}, p.product_id, {deviceId}, p.hash, {at} FROM unnest({products}, {hashes}) AS p(product_id, hash)
                ON CONFLICT (tenant_id, product_id, device_id) DO UPDATE SET hash = excluded.hash, at = excluded.at
            """, cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> DevicesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await (from d in db.Devices.AsNoTracking()
               join c in db.DeviceCredentials.AsNoTracking() on d.Id equals c.DeviceId
               where d.TenantId == tenantId && c.Status == DeviceCredentialStatus.Active
               select d.Id).ToListAsync(cancellationToken);

    public Task WakeAsync(Guid tenantId, CancellationToken cancellationToken = default) => PortalChanges.NotifyAsync(db, tenantId, null, cancellationToken);

    private static string? HashIn(string payload)
    {
        using var doc = JsonDocument.Parse(payload);
        return doc.RootElement.TryGetProperty("hash", out var h) && h.ValueKind == JsonValueKind.String && ProductPictures.IsHash(h.GetString()) ? h.GetString() : null;
    }
}
