using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Units with serial numbers, read and changed on the portal (docs/SPRINT-38.md).</summary>
internal sealed class PortalSerialStore(CloudDbContext db) : IPortalSerialStore
{
    /// <summary>After one of these the unit is not at the branch. What is left is worked out exactly by the domain.</summary>
    private static readonly string[] Gone = [nameof(SerialEntryType.Sold), nameof(SerialEntryType.GivenAsReplacement), nameof(SerialEntryType.HandedBack),
        nameof(SerialEntryType.TransferOut), nameof(SerialEntryType.Removed)];

    private sealed record UnitKey(Guid BranchId, Guid ProductId, string Serial);

    public Task<IReadOnlyList<CloudSerialEntry>> HereAsync(Guid tenantId, Guid? storeId, Guid? productId, string? text, int maxUnits, CancellationToken cancellationToken = default) =>
        UnitsAsync(tenantId, storeId, productId, text, Gone, maxUnits, cancellationToken);

    public Task<IReadOnlyList<CloudSerialEntry>> LatestAsync(Guid tenantId, Guid? storeId, Guid? productId, string? text, int maxUnits,
        CancellationToken cancellationToken = default) =>
        UnitsAsync(tenantId, storeId, productId, text, [], maxUnits, cancellationToken);

    private async Task<IReadOnlyList<CloudSerialEntry>> UnitsAsync(Guid tenantId, Guid? storeId, Guid? productId, string? text, string[] without, int max, CancellationToken ct)
    {
        var like = text is null ? null : "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var keys = await db.Database.SqlQuery<UnitKey>($"""
            SELECT branch_id, product_id, serial FROM (
                SELECT DISTINCT ON (branch_id, product_id, serial) branch_id, product_id, serial, type, occurred_at
                FROM reporting.serial_entries
                WHERE tenant_id = {tenantId} AND ({storeId}::uuid IS NULL OR branch_id = {storeId}::uuid) AND ({productId}::uuid IS NULL OR product_id = {productId}::uuid)
                  AND ({like}::text IS NULL OR serial ILIKE {like}::text OR serial2 ILIKE {like}::text OR payload->>'productName' ILIKE {like}::text
                       OR payload->>'sku' ILIKE {like}::text)
                ORDER BY branch_id, product_id, serial, occurred_at DESC, id DESC) latest
            WHERE NOT type = ANY ({without})
            ORDER BY occurred_at DESC, serial LIMIT {max}
            """).ToListAsync(ct);
        if (keys.Count == 0)
        {
            return [];
        }

        var (products, serials) = (keys.Select(k => k.ProductId).Distinct().ToList(), keys.Select(k => k.Serial).Distinct().ToList());
        var wanted = keys.ToHashSet();
        return (await CloudGadgetStore.ReadAsync(db, Entries(tenantId).Where(x => products.Contains(x.ProductId) && serials.Contains(x.Serial)), ct))
            .Where(e => wanted.Contains(new UnitKey(e.BranchId, e.Entry.ProductId, e.Entry.Serial))).ToList();
    }

    private IQueryable<CloudSerialEntryRecord> Entries(Guid tenantId) => db.SerialEntries.AsNoTracking().Where(x => x.TenantId == tenantId);

    public async Task<IReadOnlyList<CloudSerialEntry>> UnitAsync(Guid tenantId, Guid storeId, Guid productId, string serial, CancellationToken cancellationToken = default) =>
        await CloudGadgetStore.ReadAsync(db, Entries(tenantId).Where(x => x.BranchId == storeId && x.ProductId == productId && x.Serial == serial), cancellationToken);

    public async Task<IReadOnlyList<CloudSerialEntry>> OfDocumentAsync(Guid tenantId, Guid storeId, Guid documentId, CancellationToken cancellationToken = default)
    {
        var id = documentId.ToString("D");
        return await CloudGadgetStore.ReadAsync(db, db.SerialEntries.FromSql(
            $"SELECT * FROM reporting.serial_entries WHERE tenant_id = {tenantId} AND branch_id = {storeId} AND payload->>'documentId' = {id}").AsNoTracking(), cancellationToken);
    }

    public async Task SaveAsync(Guid tenantId, PortalSerialWrite write, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await WriteAsync(db, tenantId, write, at, cancellationToken);
        await PortalChanges.NotifyAsync(db, tenantId, null, cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Inside the transaction of the step that moved the units, after its other locks (stock, then transfers, then this one). Checks and writes
    /// under the lock, so two people can't take the same unit.
    /// </summary>
    internal static async Task WriteAsync(CloudDbContext db, Guid tenantId, PortalSerialWrite write, DateTimeOffset at, CancellationToken ct)
    {
        if (write.Changes.Count == 0)
        {
            return;
        }

        await CloudGadgetStore.LockAsync(db, tenantId, ct);
        var products = write.Changes.Select(c => c.ProductId).Distinct().ToList();
        var codes = write.Changes.SelectMany(c => c.Serial.Second is { } second ? new[] { c.Serial.First, second } : [c.Serial.First]).Distinct().ToList();
        var units = db.SerialEntries.AsNoTracking().Where(x => x.TenantId == tenantId && products.Contains(x.ProductId)
            && (codes.Contains(x.Serial) || (x.Serial2 != null && codes.Contains(x.Serial2)))).Select(x => new { x.ProductId, x.Serial }).Distinct();
        var known = await CloudGadgetStore.ReadAsync(db, from x in db.SerialEntries.AsNoTracking()
            join u in units on new { x.ProductId, x.Serial } equals new { u.ProductId, u.Serial }
            where x.TenantId == tenantId
            select x, ct);
        var store = new CloudGadgetStore(db);
        foreach (var part in PortalSerials.Decide(write, known, at).Chunk(SerialsPayload.MaxEntries))
        {
            var id = Guid.CreateVersion7();
            await CloudGadgetStore.InsertAsync(db, new CloudStoreEvent(id, tenantId, write.StoreId, false, GadgetEvents.Serials, id, write.StoreId,
                JsonSerializer.Serialize(new SerialsPayload(id, tenantId, write.StoreId, write.StoreId, part), GadgetEvents.Json), at, at), ct);
            await store.AddSerialsAsync(tenantId, write.StoreId, write.StoreId, part, ct);
        }
    }
}
