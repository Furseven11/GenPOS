using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

internal sealed class PortalDeviceLogs(CloudDbContext db) : IPortalDeviceLogs
{
    private static readonly Dictionary<string, string> None = [];

    public async Task<IReadOnlyList<PortalLogLine>> ListAsync(Guid tenantId, PortalLogFilter filter, int max, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var rows = await db.DeviceLog.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.OccurredAt >= filter.From && l.OccurredAt < filter.To
                        && (filter.StoreId == null || l.BranchId == filter.StoreId) && (filter.DeviceId == null || l.DeviceId == filter.DeviceId)
                        && (filter.UserId == null || l.UserId == filter.UserId) && (filter.Kind == null || l.Kind == filter.Kind)
                        && (!filter.NeedsLook || l.NeedsLook))
            .OrderByDescending(l => l.OccurredAt).ThenByDescending(l => l.Sequence).ThenByDescending(l => l.Id)
            .Take(max).ToListAsync(cancellationToken);
        var lines = rows.Select(l => new PortalLogLine(l.Id, l.OccurredAt, l.Sequence, l.BranchId, l.DeviceId, l.UserId, l.Action, l.Kind, l.NeedsLook,
            l.EntityType, l.EntityId, Read(l.Facts), Read(l.Before)));
        if (filter.NeedsLook || filter.Kind is not (null or DeviceLogKinds.Sales))
        {
            return lines.ToList();
        }

        // Sales are not in the log: they were uploaded as sales.
        var sales = await db.Sales.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.OccurredAt >= filter.From && s.OccurredAt < filter.To
                        && (filter.StoreId == null || s.BranchId == filter.StoreId) && (filter.DeviceId == null || s.DeviceId == filter.DeviceId)
                        && (filter.UserId == null || s.UserId == filter.UserId))
            .OrderByDescending(s => s.OccurredAt).ThenByDescending(s => s.Id).Take(max)
            .Select(s => new { s.Id, s.OccurredAt, s.BranchId, s.DeviceId, s.UserId, Number = s.SeriesNumber ?? s.Number, s.Total, s.LineCount })
            .ToListAsync(cancellationToken);
        return lines.Concat(sales.Select(s => new PortalLogLine(s.Id, s.OccurredAt, 0, s.BranchId, s.DeviceId, s.UserId, "sale.completed", DeviceLogKinds.Sales,
                false, "sale", s.Id, new Dictionary<string, string>
                {
                    ["sale"] = s.Number, ["total"] = s.Total.ToString(CultureInfo.InvariantCulture), ["items"] = s.LineCount.ToString(CultureInfo.InvariantCulture),
                }, None)))
            .OrderByDescending(l => l.OccurredAt).Take(max).ToList(); // a stable sort: both lists are in order already
    }

    public async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var names = await db.Products.AsNoTracking().Where(p => p.TenantId == tenantId && ids.Contains(p.Id)).Select(p => new { p.Id, p.Name })
            .Concat(db.Customers.AsNoTracking().Where(c => c.TenantId == tenantId && ids.Contains(c.Id)).Select(c => new { c.Id, c.Name }))
            .Concat(db.Suppliers.AsNoTracking().Where(s => s.TenantId == tenantId && ids.Contains(s.Id)).Select(s => new { s.Id, s.Name }))
            .ToListAsync(cancellationToken);
        return names.DistinctBy(n => n.Id).ToDictionary(n => n.Id, n => n.Name);
    }

    private static Dictionary<string, string> Read(string? json) => json is null ? None : JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? None;
}
