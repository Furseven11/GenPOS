using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

internal sealed class PortalDeliveryQueries(CloudDbContext db) : IPortalDeliveryQueries
{
    public Task<IReadOnlyList<PortalDeliveryRow>> ListAsync(Guid tenantId, Guid? storeId, BusinessArea? service, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        ReadAsync(tenantId, db.Deliveries.Where(d => d.TenantId == tenantId && (storeId == null || d.BranchId == storeId) && (service == null || d.Area == service)
            && d.ReceivedAt >= fromUtc && d.ReceivedAt < toUtc && d.CancelledAt == null), cancellationToken);

    public async Task<PortalDeliveryRow?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        (await ReadAsync(tenantId, db.Deliveries.Where(d => d.TenantId == tenantId && d.Id == id), cancellationToken)).SingleOrDefault();

    private async Task<IReadOnlyList<PortalDeliveryRow>> ReadAsync(Guid tenantId, IQueryable<CloudDeliveryRecord> which, CancellationToken ct)
    {
        var found = await (from x in which.AsNoTracking()
                           join d in db.Devices.AsNoTracking() on x.DeviceId equals d.Id into ds
                           from d in ds.DefaultIfEmpty()
                           orderby x.ReceivedAt descending, x.Id descending
                           select new { Delivery = x, Counter = d == null ? null : d.DeviceName }).ToListAsync(ct);
        var ids = found.ConvertAll(f => f.Delivery.Id);
        var dates = (await db.StockExpiries.AsNoTracking().Where(x => x.TenantId == tenantId && x.DocumentId != null && ids.Contains(x.DocumentId.Value) && x.MovementId != null)
            .Select(x => new { Movement = x.MovementId!.Value, x.ExpiresOn }).ToListAsync(ct)).GroupBy(x => x.Movement).ToDictionary(g => g.Key, g => g.First().ExpiresOn);
        var lines = (await (from m in db.StockMovements.AsNoTracking()
                            where m.TenantId == tenantId && m.DocumentId != null && ids.Contains(m.DocumentId.Value) && m.ReversalOfId == null
                            join p in db.Products.IgnoreQueryFilters().AsNoTracking() on m.ProductId equals p.Id into ps
                            from p in ps.DefaultIfEmpty()
                            join u in db.Units.AsNoTracking() on m.UnitId equals u.Id into us
                            from u in us.DefaultIfEmpty()
                            orderby m.Seq
                            select new { m.Id, m.DocumentId, Name = p == null ? "?" : p.Name, Sku = p == null ? "" : p.Sku,
                                Unit = u == null ? null : new UnitWords(u.Id, u.Code, u.Name, true).Label, m.QuantityEntered, m.QuantityDelta, m.UnitCost }).ToListAsync(ct))
            .ToLookup(m => m.DocumentId!.Value, m => DeliveryLine.Of(m.Name, m.Sku, m.Unit, m.QuantityEntered, m.QuantityDelta, m.UnitCost, dates.TryGetValue(m.Id, out var day) ? day : null));
        return found.ConvertAll(f => new PortalDeliveryRow(f.Delivery.Id, f.Delivery.BranchId, f.Delivery.DeviceId is null, f.Counter, f.Delivery.Number, f.Delivery.Supplier, f.Delivery.SupplierId,
            f.Delivery.Reference, f.Delivery.Notes, f.Delivery.Area, f.Delivery.ReceivedAt, f.Delivery.CancelledAt, f.Delivery.Total, f.Delivery.Owed, f.Delivery.DueDate,
            lines[f.Delivery.Id].ToList()));
    }
}
