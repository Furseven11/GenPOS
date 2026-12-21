using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>
/// Inbox processing store (Sprint 10). Writes are idempotent: a sale is inserted only if missing, a void sets the void
/// columns only if still empty. All SQL values are parameters (interpolated SQL is parameterised).
/// </summary>
internal sealed class CloudInboxProcessing(CloudDbContext db) : ICloudInboxProcessing
{
    public const string Pending = "pending";
    public const string Processed = "processed";
    public const string Parked = "parked";

    public async Task<IReadOnlyList<PendingInboxEvent>> NextPendingAsync(int max, CancellationToken cancellationToken = default) =>
        await db.SyncInbox.AsNoTracking()
            .Where(x => x.ProcessingStatus == Pending)
            .OrderBy(x => x.ReceivedAt).ThenBy(x => x.OccurredAt).ThenBy(x => x.Id)
            .Take(Math.Clamp(max, 1, 1000))
            .Select(x => new PendingInboxEvent(x.Id, x.TenantId, x.BranchId, x.SourceDeviceId, x.EventType, x.AggregateId, x.Payload,
                x.OccurredAt, x.ReceivedAt))
            .ToListAsync(cancellationToken);

    public Task MarkProcessedAsync(Guid inboxId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        db.SyncInbox.Where(x => x.Id == inboxId).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.ProcessingStatus, Processed)
            .SetProperty(x => x.ProcessedAt, at)
            .SetProperty(x => x.Error, (string?)null), cancellationToken);

    public Task MarkParkedAsync(Guid inboxId, string error, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        db.SyncInbox.Where(x => x.Id == inboxId).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.ProcessingStatus, Parked)
            .SetProperty(x => x.ProcessedAt, at)
            .SetProperty(x => x.Error, error.Length <= 1000 ? error : error[..1000]), cancellationToken);

    public async Task UpsertSaleAsync(CloudSaleRow s, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(s);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.sales
                (id, tenant_id, branch_id, device_id, user_id, number, series_number, occurred_at, gross, discounts, total, vat,
                 order_type, line_count, inbox_event_id)
            VALUES
                ({s.Id}, {s.TenantId}, {s.BranchId}, {s.DeviceId}, {s.UserId}, {s.Number}, {s.SeriesNumber}, {s.OccurredAt}, {s.Gross},
                 {s.Discounts}, {s.Total}, {s.Vat}, {s.OrderType}, {s.LineCount}, {s.InboxEventId})
            ON CONFLICT (id) DO NOTHING
            """, cancellationToken);
    }

    public Task MarkSaleVoidedAsync(Guid tenantId, Guid saleId, DateTimeOffset voidedAt, string? voidNumber,
        CancellationToken cancellationToken = default) =>
        db.Sales.Where(x => x.Id == saleId && x.TenantId == tenantId && x.VoidedAt == null).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.VoidedAt, voidedAt)
            .SetProperty(x => x.VoidNumber, voidNumber), cancellationToken);

    public async Task<IReadOnlyList<ParkedInboxEvent>> ListParkedAsync(int max, CancellationToken cancellationToken = default) =>
        await db.SyncInbox.AsNoTracking()
            .Where(x => x.ProcessingStatus == Parked)
            .OrderByDescending(x => x.ReceivedAt)
            .Take(Math.Clamp(max, 1, 500))
            .Select(x => new ParkedInboxEvent(x.Id, x.SourceDeviceId, x.EventType, x.AggregateId, x.ReceivedAt, x.Error))
            .ToListAsync(cancellationToken);

    public Task<int> RequeueParkedAsync(CancellationToken cancellationToken = default) =>
        db.SyncInbox.Where(x => x.ProcessingStatus == Parked).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.ProcessingStatus, Pending)
            .SetProperty(x => x.ProcessedAt, (DateTimeOffset?)null), cancellationToken);

    public async Task<IReadOnlyList<DeviceSyncSummary>> DeviceSummaryAsync(CancellationToken cancellationToken = default)
    {
        var counts = await db.SyncInbox.AsNoTracking()
            .GroupBy(x => x.SourceDeviceId)
            .Select(g => new
            {
                DeviceId = g.Key,
                Last = g.Max(x => x.ReceivedAt),
                Pending = g.Count(x => x.ProcessingStatus == Pending),
                Processed = g.Count(x => x.ProcessingStatus == Processed),
                Parked = g.Count(x => x.ProcessingStatus == Parked),
            })
            .ToListAsync(cancellationToken);
        var devices = await db.Devices.AsNoTracking().Select(d => new { d.Id, d.DeviceName, d.TenantId }).ToListAsync(cancellationToken);
        var byId = devices.ToDictionary(d => d.Id);
        return devices.Select(d => d.Id).Union(counts.Select(c => c.DeviceId))
            .Select(id =>
            {
                var c = counts.FirstOrDefault(x => x.DeviceId == id);
                var d = byId.GetValueOrDefault(id);
                return new DeviceSyncSummary(id, d?.DeviceName, d?.TenantId, c?.Last, c?.Pending ?? 0, c?.Processed ?? 0, c?.Parked ?? 0);
            })
            .OrderBy(x => x.DeviceName)
            .ToList();
    }
}
