using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>Expiration dates on the server (docs/SPRINT-51.md), written the same way for the counters and the portal.</summary>
internal static class CloudExpiries
{
    public static Task FileAsync(CloudDbContext db, Guid tenantId, Guid branchId, CloudExpiryRow x, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT reporting.file_stock_expiry({x.Id}, {tenantId}, {branchId}, {x.ProductId}, {(int?)x.Area}::int, {x.ExpiresOn}, {x.Quantity}, {x.MovementId}::uuid,
                {x.DocumentId}::uuid, {x.CreatedAt}, {x.ClosedAt}::timestamptz)
            """, ct);

    public static Task SetDaysAsync(CloudDbContext db, Guid tenantId, Guid branchId, int days, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT sync.set_expiry_days({tenantId}, {branchId}, {days}, {at})", ct);

    public static async Task<int> DaysAsync(CloudDbContext db, Guid tenantId, Guid branchId, CancellationToken ct) =>
        await db.StockRules.AsNoTracking().Where(r => r.TenantId == tenantId && r.BranchId == branchId).Select(r => (int?)r.ExpiryDays).FirstOrDefaultAsync(ct)
        ?? ExpiryHandler.DefaultWarnDays;
}
