using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

internal sealed class CloudDeviceLogStore(CloudDbContext db) : ICloudDeviceLogStore
{
    public async Task AddAsync(Guid tenantId, Guid branchId, Guid deviceId, IReadOnlyList<DeviceLogEntryDto> entries, DateTimeOffset receivedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
        {
            return;
        }

        // One statement for the whole batch; a line that is here already is left as it is.
        var ids = entries.Select(e => e.Id).ToArray();
        var sequences = entries.Select(e => e.Sequence).ToArray();
        var times = entries.Select(e => e.OccurredAt.ToUniversalTime()).ToArray();
        var users = entries.Select(e => e.UserId).ToArray();
        var actions = entries.Select(e => e.Action).ToArray();
        var kinds = entries.Select(e => DeviceLogKinds.Of(e.Action)).ToArray();
        var looks = entries.Select(e => DeviceLogKinds.NeedsLook(e.Action, e.Facts)).ToArray();
        var types = entries.Select(e => e.EntityType).ToArray();
        var entities = entries.Select(e => e.EntityId).ToArray();
        var facts = entries.Select(e => JsonSerializer.Serialize(e.Facts ?? new Dictionary<string, string>())).ToArray();
        var before = entries.Select(e => e.Before is { Count: > 0 } ? JsonSerializer.Serialize(e.Before) : null).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO reporting.device_log (tenant_id, id, branch_id, device_id, sequence, occurred_at, received_at, user_id, action, kind, needs_look,
                    entity_type, entity_id, facts, before)
                SELECT {tenantId}, e.id, {branchId}, {deviceId}, e.sequence, e.occurred_at, {receivedAt}, e.user_id, e.action, e.kind, e.needs_look,
                    e.entity_type, e.entity_id, e.facts::jsonb, e.before::jsonb
                FROM unnest({ids}, {sequences}, {times}, {users}, {actions}, {kinds}, {looks}, {types}, {entities}, {facts}, {before})
                    AS e(id, sequence, occurred_at, user_id, action, kind, needs_look, entity_type, entity_id, facts, before)
                ON CONFLICT (tenant_id, id) DO NOTHING
            """, cancellationToken);
    }
}
