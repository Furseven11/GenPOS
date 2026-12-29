using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Portal read side. Every query filters on the tenant passed by the caller (from the signed-in user).</summary>
internal sealed class PortalQueries(CloudDbContext db) : IPortalQueries
{
    public async Task<IReadOnlyList<PortalStore>> StoresAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Branches.AsNoTracking()
            .Where(b => b.TenantId == tenantId)
            .OrderBy(b => b.Name)
            .Select(b => new PortalStore(b.Id, b.Code, b.Name, b.TimeZone))
            .ToListAsync(cancellationToken);

    public async Task<string?> BusinessNameAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Name).FirstOrDefaultAsync(cancellationToken);

    public async Task<string?> TenantCodeAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => t.Code).FirstOrDefaultAsync(cancellationToken);

    private IQueryable<Persistence.Records.CloudSaleRecord> Sales(Guid tenantId, Guid? storeId, DateTimeOffset from, DateTimeOffset to) =>
        db.Sales.AsNoTracking().Where(s => s.TenantId == tenantId && s.OccurredAt >= from && s.OccurredAt < to
                                           && (storeId == null || s.BranchId == storeId));

    public async Task<IReadOnlyList<PortalSalesTotals>> SalesByStoreAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc,
        DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var totals = await Sales(tenantId, storeId, fromUtc, toUtc)
            .GroupBy(s => s.BranchId)
            .Select(g => new
            {
                g.Key,
                Count = g.Count(s => s.VoidedAt == null),
                Net = g.Where(s => s.VoidedAt == null).Sum(s => s.Total),
                Discounts = g.Where(s => s.VoidedAt == null).Sum(s => s.Discounts),
                Vat = g.Where(s => s.VoidedAt == null).Sum(s => s.Vat),
                Voids = g.Count(s => s.VoidedAt != null),
                VoidAmount = g.Where(s => s.VoidedAt != null).Sum(s => s.Total),
                Last = g.Max(s => (DateTimeOffset?)s.OccurredAt),
            })
            .ToListAsync(cancellationToken);
        var stores = await StoresAsync(tenantId, cancellationToken);
        return stores.Where(s => storeId is null || s.Id == storeId)
            .Select(s =>
            {
                var t = totals.FirstOrDefault(x => x.Key == s.Id);
                return new PortalSalesTotals(s.Id, s.Name, null, t?.Count ?? 0, t?.Net ?? 0, t?.Discounts ?? 0, t?.Vat ?? 0,
                    t?.Voids ?? 0, t?.VoidAmount ?? 0, t?.Last);
            })
            .OrderByDescending(s => s.NetSales).ThenBy(s => s.Name)
            .ToList();
    }

    public async Task<IReadOnlyList<PortalSalesTotals>> SalesByDeviceAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc,
        DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var totals = await Sales(tenantId, storeId, fromUtc, toUtc)
            .GroupBy(s => s.DeviceId)
            .Select(g => new
            {
                g.Key,
                Count = g.Count(s => s.VoidedAt == null),
                Net = g.Where(s => s.VoidedAt == null).Sum(s => s.Total),
                Discounts = g.Where(s => s.VoidedAt == null).Sum(s => s.Discounts),
                Vat = g.Where(s => s.VoidedAt == null).Sum(s => s.Vat),
                Voids = g.Count(s => s.VoidedAt != null),
                VoidAmount = g.Where(s => s.VoidedAt != null).Sum(s => s.Total),
                Last = g.Max(s => (DateTimeOffset?)s.OccurredAt),
            })
            .ToListAsync(cancellationToken);
        var devices = await (from d in db.Devices.AsNoTracking()
                             join b in db.Branches.AsNoTracking() on d.BranchId equals b.Id
                             where d.TenantId == tenantId && (storeId == null || d.BranchId == storeId)
                             select new { d.Id, d.DeviceName, StoreName = b.Name }).ToListAsync(cancellationToken);
        return devices
            .Select(d =>
            {
                var t = totals.FirstOrDefault(x => x.Key == d.Id);
                return new PortalSalesTotals(d.Id, d.DeviceName, d.StoreName, t?.Count ?? 0, t?.Net ?? 0, t?.Discounts ?? 0, t?.Vat ?? 0,
                    t?.Voids ?? 0, t?.VoidAmount ?? 0, t?.Last);
            })
            .OrderByDescending(s => s.NetSales).ThenBy(s => s.Name)
            .ToList();
    }

    public async Task<IReadOnlyList<(DateTimeOffset OccurredAt, decimal Total)>> SaleTimesAsync(Guid tenantId, Guid? storeId,
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var rows = await Sales(tenantId, storeId, fromUtc, toUtc).Where(s => s.VoidedAt == null)
            .Select(s => new { s.OccurredAt, s.Total }).ToListAsync(cancellationToken);
        return rows.Select(r => (r.OccurredAt, r.Total)).ToList();
    }

    public async Task<IReadOnlyList<PortalSaleRow>> SalesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        int max, CancellationToken cancellationToken = default) =>
        await (from s in Sales(tenantId, storeId, fromUtc, toUtc)
               join b in db.Branches.AsNoTracking() on s.BranchId equals b.Id
               join d in db.Devices.AsNoTracking() on s.DeviceId equals d.Id into ds
               from d in ds.DefaultIfEmpty()
               orderby s.OccurredAt descending
               select new PortalSaleRow(s.Id, s.Number, s.SeriesNumber, s.OccurredAt, b.Name, d == null ? "?" : d.DeviceName,
                   s.Total, s.Discounts, s.LineCount, s.OrderType, s.VoidedAt, s.VoidNumber))
            .Take(Math.Clamp(max, 1, 1000))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PortalDevice>> DevicesAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var devices = await (from d in db.Devices.AsNoTracking()
                             join b in db.Branches.AsNoTracking() on d.BranchId equals b.Id
                             join c in db.DeviceCredentials.AsNoTracking() on d.Id equals c.DeviceId into cs
                             from c in cs.DefaultIfEmpty()
                             where d.TenantId == tenantId
                             orderby b.Name, d.DeviceName
                             select new
                             {
                                 d.Id, d.DeviceName, d.BranchId, StoreName = b.Name, d.Platform, d.AppVersion, d.LastSeenAt,
                                 Revoked = c != null && c.Status == DeviceCredentialStatus.Revoked,
                                 RevokedAt = c == null ? null : c.RevokedAt,
                                 RevokedReason = c == null ? null : c.RevokedReason,
                             }).ToListAsync(cancellationToken);
        var ids = devices.Select(d => d.Id).ToList();
        var counts = await db.SyncInbox.AsNoTracking()
            .Where(x => ids.Contains(x.SourceDeviceId))
            .GroupBy(x => x.SourceDeviceId)
            .Select(g => new
            {
                g.Key,
                Last = g.Max(x => (DateTimeOffset?)x.ReceivedAt),
                Waiting = g.Count(x => x.ProcessingStatus == CloudInboxProcessing.Pending),
                Done = g.Count(x => x.ProcessingStatus == CloudInboxProcessing.Processed),
                Parked = g.Count(x => x.ProcessingStatus == CloudInboxProcessing.Parked),
            })
            .ToListAsync(cancellationToken);
        return devices.Select(d =>
        {
            var c = counts.FirstOrDefault(x => x.Key == d.Id);
            return new PortalDevice(d.Id, d.DeviceName, d.BranchId, d.StoreName, d.Platform.ToString(), d.AppVersion, d.LastSeenAt,
                c?.Last, c?.Waiting ?? 0, c?.Done ?? 0, c?.Parked ?? 0, d.Revoked, d.RevokedAt, d.RevokedReason);
        }).ToList();
    }

    public async Task<IReadOnlyList<PortalParkedRecord>> ParkedAsync(Guid tenantId, int max, CancellationToken cancellationToken = default) =>
        await (from x in db.SyncInbox.AsNoTracking()
               join d in db.Devices.AsNoTracking() on x.SourceDeviceId equals d.Id
               where d.TenantId == tenantId && x.ProcessingStatus == CloudInboxProcessing.Parked
               orderby x.ReceivedAt descending
               select new PortalParkedRecord(x.Id, d.DeviceName, x.EventType, x.OccurredAt, x.ReceivedAt, x.Error))
            .Take(Math.Clamp(max, 1, 500))
            .ToListAsync(cancellationToken);

    public Task<int> RequeueParkedAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var deviceIds = db.Devices.Where(d => d.TenantId == tenantId).Select(d => d.Id);
        return db.SyncInbox
            .Where(x => x.ProcessingStatus == CloudInboxProcessing.Parked && deviceIds.Contains(x.SourceDeviceId))
            .ExecuteUpdateAsync(u => u
                .SetProperty(x => x.ProcessingStatus, CloudInboxProcessing.Pending)
                .SetProperty(x => x.ProcessedAt, (DateTimeOffset?)null), cancellationToken);
    }
}
