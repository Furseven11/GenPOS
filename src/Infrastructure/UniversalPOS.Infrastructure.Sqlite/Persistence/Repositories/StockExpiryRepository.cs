using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Converters;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

/// <summary>Expiration dates of stock (docs/SPRINT-51.md).</summary>
internal sealed class StockExpiryRepository(LocalDbContext db) : IStockExpiryRepository
{
    public async Task<StockExpiry?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.StockExpiries.Local.FirstOrDefault(x => x.Id == id) ?? await db.StockExpiries.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    public async Task<IReadOnlyList<StockExpiry>> ListByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        await db.StockExpiries.Where(x => x.DocumentId == documentId && x.ClosedAt == null).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> ProductsUntilAsync(Guid branchId, DateOnly until, CancellationToken cancellationToken = default) =>
        await db.StockExpiries.AsNoTracking().Where(x => x.BranchId == branchId && x.ClosedAt == null && !x.UsedUp && x.ExpiresOn <= until)
            .Select(x => x.ProductId).Distinct().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<StockExpiry>> ListOpenAsync(Guid branchId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        var rows = new List<StockExpiry>();
        foreach (var chunk in productIds.Distinct().Chunk(500))
        {
            rows.AddRange(await db.StockExpiries.AsNoTracking().Where(x => x.BranchId == branchId && chunk.Contains(x.ProductId) && x.ClosedAt == null && !x.UsedUp)
                .ToListAsync(cancellationToken));
        }

        // What this unit of work has changed but not saved yet takes the place of the saved row.
        var changed = db.StockExpiries.Local.Where(x => x.BranchId == branchId && productIds.Contains(x.ProductId))
            .Where(x => db.Entry(x).State is EntityState.Added or EntityState.Modified).ToList();
        return [.. rows.Where(x => changed.TrueForAll(c => c.Id != x.Id)), .. changed.Where(x => x.IsOpen && !x.UsedUp)];
    }

    public async Task<IReadOnlyList<StockExpiry>> ListPastAsync(Guid branchId, IReadOnlyCollection<Guid> productIds, DateTimeOffset closedAfter, DateOnly from,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<StockExpiry>();
        foreach (var chunk in productIds.Distinct().Chunk(500))
        {
            rows.AddRange(await db.StockExpiries.AsNoTracking().Where(x => x.BranchId == branchId && chunk.Contains(x.ProductId)
                && ((x.ClosedAt != null && x.ClosedAt > closedAfter) || (x.ClosedAt == null && x.UsedUp && x.ExpiresOn >= from))).ToListAsync(cancellationToken));
        }

        return rows;
    }

    public async Task<decimal> ChangedSinceAsync(Guid branchId, Guid productId, BusinessArea area, DateTimeOffset after, CancellationToken cancellationToken = default)
    {
        var from = UtcDateTimeOffsetToStringConverter.ToText(after);
        var sum = await db.Database.SqlQuery<long>($"""
            SELECT COALESCE(SUM(quantity_delta), 0) AS "Value" FROM stock_movements
            WHERE branch_id = {branchId} AND product_id = {productId} AND occurred_at > {from} AND area = {(int)area}
            """).ToListAsync(cancellationToken);
        return sum[0] / 10_000m; // quantities are stored ×10,000
    }

    public async Task MarkUsedUpAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        foreach (var chunk in ids.Chunk(500))
        {
            await db.StockExpiries.Where(x => chunk.Contains(x.Id)).ExecuteUpdateAsync(s => s.SetProperty(x => x.UsedUp, true), cancellationToken);
        }
    }

    public void Add(StockExpiry expiry) => db.StockExpiries.Add(expiry);
}
