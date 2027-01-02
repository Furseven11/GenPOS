using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

/// <summary>Deliveries of the branch (docs/SPRINT-54.md).</summary>
internal sealed class DeliveryRepository(LocalDbContext db) : IDeliveryRepository
{
    public async Task<IReadOnlyDictionary<Guid, BranchDelivery>> CopiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        await db.BranchDeliveries.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);

    public void Add(BranchDelivery copy) => db.BranchDeliveries.Add(copy);

    public async Task<DeliveryFacts> FactsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, BusinessArea? area, CancellationToken cancellationToken = default)
    {
        var copies = await db.BranchDeliveries.AsNoTracking()
            .Where(x => x.BranchId == branchId && x.ReceivedAt >= fromUtc && x.ReceivedAt < toUtc && x.CancelledAt == null).ToListAsync(cancellationToken);
        var own = await db.StockDocuments.AsNoTracking().IgnoreAutoIncludes()
            .Where(d => d.BranchId == branchId && d.Type == StockDocumentType.Delivery && d.Status == StockDocumentStatus.Posted && d.ReversalOfId == null
                && d.PostedAt >= fromUtc && d.PostedAt < toUtc)
            .Select(d => new { d.Id, d.Number, d.PostedAt, d.Supplier, d.SupplierId, d.Reference, d.Notes, d.Area }).ToListAsync(cancellationToken);

        // Cancelled on this device and not uploaded yet: the copy doesn't know it.
        var cancelled = (await Chunked(copies.ConvertAll(c => c.Id), ids => db.StockDocuments.AsNoTracking().IgnoreAutoIncludes()
            .Where(d => ids.Contains(d.Id) && d.Status == StockDocumentStatus.Reversed).Select(d => d.Id).ToListAsync(cancellationToken))).ToHashSet();
        copies.RemoveAll(c => cancelled.Contains(c.Id));

        var wanted = own.Select(d => d.Id).Union(copies.Select(c => c.Id)).ToList();
        var lines = await Chunked(wanted, ids => (from m in db.StockMovements.AsNoTracking()
                                                  where m.BranchId == branchId && m.DocumentId != null && ids.Contains(m.DocumentId.Value) && m.ReversalOfId == null
                                                  join p in db.Products.AsNoTracking().IgnoreAutoIncludes() on m.ProductId equals p.Id
                                                  join u in db.Units.AsNoTracking() on m.UnitId equals u.Id
                                                  orderby m.Id
                                                  select new { m.Id, m.DocumentId, m.Area, p.Name, p.Sku, UnitId = u.Id, UnitCode = u.Code, UnitName = u.Name, m.QuantityEntered, m.QuantityDelta, m.UnitCost })
            .ToListAsync(cancellationToken));
        var dates = (await Chunked(wanted, ids => db.StockExpiries.AsNoTracking().Where(x => x.DocumentId != null && ids.Contains(x.DocumentId.Value) && x.MovementId != null)
            .Select(x => new { Movement = x.MovementId!.Value, x.ExpiresOn }).ToListAsync(cancellationToken))).GroupBy(x => x.Movement).ToDictionary(g => g.Key, g => g.First().ExpiresOn);
        var areas = lines.GroupBy(l => l.DocumentId!.Value).ToDictionary(g => g.Key, g => g.First().Area);

        var of = copies.ToDictionary(c => c.Id);
        var headers = own.Where(d => area is null || (d.Area ?? areas.GetValueOrDefault(d.Id, BusinessArea.Store)) == area).Select(d =>
        {
            var copy = of.GetValueOrDefault(d.Id);
            return new DeliveryHeader(d.Id, d.Number ?? string.Empty, d.PostedAt!.Value, true, false, copy?.Counter, d.Supplier, d.SupplierId, d.Reference, d.Notes, copy is not null,
                copy?.Total.Amount ?? 0, copy?.Owed?.Amount, copy?.DueOn);
        }).ToList();
        var ownIds = own.Select(d => d.Id).ToHashSet();
        headers.AddRange(copies.Where(c => !ownIds.Contains(c.Id) && (area is null || c.Area == area)).Select(c =>
            new DeliveryHeader(c.Id, c.Number, c.ReceivedAt, false, c.DeviceId is null, c.Counter, c.Supplier, c.SupplierId, c.Reference, c.Notes, true, c.Total.Amount, c.Owed?.Amount, c.DueOn)));

        // Waiting to be uploaded, by the record they are about.
        var waiting = (await db.SyncOutbox.AsNoTracking().Where(o => o.EventType == PurchasingEvents.LedgerPosted && o.SyncStatus != OutboxStatus.Acked)
            .Select(o => o.AggregateId).ToListAsync(cancellationToken)).ToHashSet();
        var account = (await db.SupplierTransactions.AsNoTracking().Where(l => l.BranchId == branchId)
            .Select(l => new { l.Id, l.SupplierId, l.Type, l.Amount, l.DueDate, l.ReferenceType, l.ReferenceId, l.ReversalOfId, l.OccurredAt }).ToListAsync(cancellationToken))
            .ConvertAll(l => new SupplierAccountLine(l.Id, l.SupplierId, l.Type.ToString(), l.Amount.Amount, l.DueDate, l.ReferenceType == "delivery" ? l.ReferenceId : null,
                l.ReversalOfId, l.OccurredAt, !waiting.Contains(l.Id)));
        var open = (await db.BranchDeliveries.AsNoTracking().Where(x => x.BranchId == branchId && x.CancelledAt == null && x.Owed != null && x.SupplierId != null)
            .Select(x => new { x.Id, x.SupplierId, x.ReceivedAt, x.Total, x.Owed }).ToListAsync(cancellationToken))
            .ConvertAll(x => new OpenDelivery(x.Id, x.SupplierId!.Value, x.ReceivedAt, x.Total.Amount, x.Owed!.Value.Amount));
        return new DeliveryFacts([.. headers.OrderByDescending(h => h.ReceivedAt).ThenByDescending(h => h.Id)],
            lines.ToLookup(l => l.DocumentId!.Value, l => DeliveryLine.Of(l.Name, l.Sku, new UnitWords(l.UnitId, l.UnitCode, l.UnitName).Label, l.QuantityEntered.Value, l.QuantityDelta.Value,
                l.UnitCost.Amount, dates.TryGetValue(l.Id, out var day) ? day : null)),
            await db.BranchDeliveries.AsNoTracking().AnyAsync(x => x.BranchId == branchId, cancellationToken), open, account);
    }

    /// <summary>SQLite takes a limited number of values in one question.</summary>
    private static async Task<List<T>> Chunked<T>(IReadOnlyCollection<Guid> ids, Func<Guid[], Task<List<T>>> read)
    {
        var rows = new List<T>();
        foreach (var chunk in ids.Chunk(500))
        {
            rows.AddRange(await read(chunk));
        }

        return rows;
    }
}
