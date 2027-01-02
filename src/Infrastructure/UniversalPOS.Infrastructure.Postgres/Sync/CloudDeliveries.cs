using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>Deliveries from suppliers (docs/SPRINT-54.md), written the same way for the counters and the portal.</summary>
internal static class CloudDeliveries
{
    /// <summary>After its stock changes: a record that names no service takes theirs.</summary>
    public static Task FileAsync(CloudDbContext db, Guid tenantId, Guid branchId, CloudDeliveryRow d, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT reporting.file_delivery({d.Id}, {tenantId}, {branchId}, {d.DeviceId}::uuid, {d.Number}, {d.Supplier}, {d.Reference}, {d.Notes}, {(int?)d.Area}::int,
                {d.ReceivedAt}, {d.Total}, {d.Items}, {d.Owed}::numeric)
            """, ct);

    public static Task CancelAsync(CloudDbContext db, Guid tenantId, Guid branchId, Guid id, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT reporting.cancel_delivery({tenantId}, {branchId}, {id}, {at})", ct);

    /// <summary>After a new line in the supplier's account: what is still to pay of each delivery, the oldest paid first.</summary>
    public static Task SettleAsync(CloudDbContext db, Guid tenantId, Guid branchId, Guid supplierId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT reporting.settle_deliveries({tenantId}, {branchId}, {supplierId})", ct);
}
