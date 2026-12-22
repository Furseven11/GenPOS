using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>sync.terminal_states and sync.counter_continuations (Sprint 10 Step 3c, raw SQL tables).</summary>
internal sealed class CloudTerminalStore(CloudDbContext db) : ICloudTerminalStore
{
    public Task SaveStateAsync(Guid tenantId, Guid branchId, Guid deviceId, long snapshotNo, string stateJson, DateTimeOffset at,
        CancellationToken cancellationToken = default) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.terminal_states (device_id, tenant_id, branch_id, snapshot_no, state, received_at)
            VALUES ({deviceId}, {tenantId}, {branchId}, {snapshotNo}, {stateJson}::jsonb, {at})
            ON CONFLICT (device_id) DO UPDATE SET snapshot_no = excluded.snapshot_no, state = excluded.state, received_at = excluded.received_at,
                branch_id = excluded.branch_id
            WHERE sync.terminal_states.tenant_id = excluded.tenant_id AND excluded.snapshot_no >= sync.terminal_states.snapshot_no
            """, cancellationToken);

    public async Task<IReadOnlyList<CloudCounter>> CountersAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default)
    {
        var devices = await (from d in db.Devices.AsNoTracking()
                             join c in db.DeviceCredentials.AsNoTracking() on d.Id equals c.DeviceId into cs
                             from c in cs.DefaultIfEmpty()
                             where d.TenantId == tenantId && d.BranchId == branchId
                             orderby d.DeviceName
                             select new { d.Id, d.DeviceName, Blocked = c != null && c.Status == DeviceCredentialStatus.Revoked })
            .ToListAsync(cancellationToken);
        var ids = devices.Select(d => d.Id).ToList();
        var last = await db.SyncInbox.AsNoTracking().Where(x => ids.Contains(x.SourceDeviceId)).GroupBy(x => x.SourceDeviceId)
            .Select(g => new { g.Key, At = g.Max(x => (DateTimeOffset?)x.ReceivedAt) }).ToDictionaryAsync(x => x.Key, x => x.At, cancellationToken);
        var states = (await db.Database.SqlQuery<StateRow>($"""
                SELECT device_id, state::text AS state FROM sync.terminal_states WHERE tenant_id = {tenantId} AND device_id = ANY({ids.ToArray()})
                """).ToListAsync(cancellationToken)).ToDictionary(s => s.DeviceId, s => s.State);
        var continued = (await db.Database.SqlQuery<ContinuationRow>($"""
                SELECT from_device_id, to_device_id FROM sync.counter_continuations WHERE tenant_id = {tenantId}
                """).ToListAsync(cancellationToken)).ToDictionary(c => c.FromDeviceId, c => c.ToDeviceId);
        return devices.Select(d => new CloudCounter(d.Id, d.DeviceName, d.Blocked, last.GetValueOrDefault(d.Id), states.GetValueOrDefault(d.Id),
            continued.TryGetValue(d.Id, out var to) ? to : null)).ToList();
    }

    public async Task<bool> RecordContinuationAsync(Guid tenantId, Guid fromDevice, Guid toDevice, DateTimeOffset at,
        CancellationToken cancellationToken = default) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.counter_continuations (from_device_id, to_device_id, tenant_id, at) VALUES ({fromDevice}, {toDevice}, {tenantId}, {at})
            ON CONFLICT DO NOTHING
            """, cancellationToken) == 1;

    private sealed record StateRow(Guid DeviceId, string State);

    private sealed record ContinuationRow(Guid FromDeviceId, Guid ToDeviceId);
}
