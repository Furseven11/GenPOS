using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

internal sealed class CloudMasterPull(CloudDbContext db) : ICloudMasterPull
{
    public async Task<IReadOnlyList<MasterChange>> AfterAsync(Guid tenantId, Guid deviceId, long after, int max, CancellationToken cancellationToken = default) =>
        await db.MasterRecords.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.Seq > after && m.Kind != ProductPictures.Kind && (m.Kind != CounterSettingsSync.Kind || m.Id == deviceId))
            .OrderBy(m => m.Seq)
            .Take(max)
            .Select(m => new MasterChange(m.Seq, m.Kind, m.Id, m.RowVersion, m.Payload))
            .ToListAsync(cancellationToken);
}
