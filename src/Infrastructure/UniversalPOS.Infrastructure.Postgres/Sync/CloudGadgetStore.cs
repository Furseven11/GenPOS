using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <summary>
/// sync.store_events and the serial and salesperson tables (Sprint 14). Like the transfer log, every write to the log takes a
/// lock per business first, so a device that asks for "everything after N" can't miss a row that was still being saved.
/// </summary>
internal sealed class CloudGadgetStore(CloudDbContext db) : ICloudGadgetStore
{
    public async Task AppendAsync(CloudStoreEvent row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, row.TenantId, cancellationToken);
        await InsertAsync(db, row, cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    internal static Task<int> LockAsync(CloudDbContext db, Guid tenantId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"store:" + tenantId}, 0))", ct);

    internal static Task<int> InsertAsync(CloudDbContext db, CloudStoreEvent row, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sync.store_events (id, tenant_id, branch_id, shared, kind, aggregate_id, device_id, payload, occurred_at, received_at)
            VALUES ({row.Id}, {row.TenantId}, {row.BranchId}, {row.Shared}, {row.Kind}, {row.AggregateId}, {row.DeviceId}, {row.PayloadJson}::jsonb,
                    {row.OccurredAt}, {row.ReceivedAt})
            ON CONFLICT (tenant_id, id) DO NOTHING
            """, ct);

    public async Task<IReadOnlyList<MasterChange>> AfterAsync(Guid tenantId, Guid branchId, long after, int max,
        CancellationToken cancellationToken = default) =>
        await db.StoreEvents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && (x.BranchId == branchId || x.Shared) && x.Seq > after)
            .OrderBy(x => x.Seq)
            .Take(max)
            .Select(x => new MasterChange(x.Seq, x.Kind, x.Id, 1, x.Payload))
            .ToListAsync(cancellationToken);

    public async Task AddSerialsAsync(Guid tenantId, Guid branchId, Guid deviceId, IReadOnlyList<SerialEntryPayload> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var e in entries)
        {
            var json = JsonSerializer.Serialize(e, GadgetEvents.Json);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.serial_entries (tenant_id, id, branch_id, device_id, product_id, serial, serial2, type, occurred_at, payload)
                VALUES ({tenantId}, {e.Id}, {branchId}, {deviceId}, {e.ProductId}, {e.Serial}, {e.Serial2}, {e.Type.ToString()}, {e.OccurredAt.ToUniversalTime()},
                        {json}::jsonb)
                ON CONFLICT (tenant_id, id) DO NOTHING
                """, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<CloudSerialEntry>> SerialEntriesAsync(Guid tenantId, string serial, CancellationToken cancellationToken = default)
    {
        var units = db.SerialEntries.AsNoTracking().Where(x => x.TenantId == tenantId && (x.Serial == serial || x.Serial2 == serial))
            .Select(x => new { x.ProductId, x.Serial }).Distinct();
        return await ReadAsync(db, from x in db.SerialEntries.AsNoTracking()
            join u in units on new { x.ProductId, x.Serial } equals new { u.ProductId, u.Serial }
            where x.TenantId == tenantId
            select x, cancellationToken);
    }

    public async Task SetSalespeopleAsync(Guid tenantId, Guid branchId, Guid saleId, DateTimeOffset occurredAt, IReadOnlyList<CloudSalespersonRow> rows,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var r in rows)
        {
            // A completed sale never changes, so the same rows arrive again at most.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO reporting.sale_salespeople (tenant_id, sale_id, user_id, branch_id, name, quantity, amount, cost, occurred_at)
                VALUES ({tenantId}, {saleId}, {r.UserId}, {branchId}, {r.Name}, {r.Quantity}, {r.Amount}, {r.Cost}, {occurredAt})
                ON CONFLICT (tenant_id, sale_id, user_id) DO NOTHING
                """, cancellationToken);
        }
    }

    internal static async Task<IReadOnlyList<CloudSerialEntry>> ReadAsync(CloudDbContext db,
        IQueryable<Persistence.Records.CloudSerialEntryRecord> entries, CancellationToken cancellationToken)
    {
        var rows = await (from x in entries
            join b in db.Branches.AsNoTracking() on x.BranchId equals b.Id into stores
            from b in stores.DefaultIfEmpty()
            select new { x.TenantId, x.BranchId, Store = b == null ? "?" : b.Name, x.DeviceId, x.Payload }).ToListAsync(cancellationToken);
        return rows.Select(r => new CloudSerialEntry(r.TenantId, r.BranchId, r.Store, r.DeviceId,
            JsonSerializer.Deserialize<SerialEntryPayload>(r.Payload, GadgetEvents.Json)!)).ToList();
    }
}
