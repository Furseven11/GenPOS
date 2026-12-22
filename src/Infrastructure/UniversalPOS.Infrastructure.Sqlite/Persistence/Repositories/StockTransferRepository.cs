using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class StockTransferRepository(LocalDbContext db) : IStockTransferRepository
{
    public async Task<StockTransfer?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.StockTransfers.Local.FirstOrDefault(t => t.Id == id)
        ?? await db.StockTransfers.AsSplitQuery().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<StockTransfer>> ListAsync(Guid branchId, bool openOnly, int take, CancellationToken cancellationToken = default)
    {
        // A draft of this device; a transfer to this store is only downloaded once sent.
        var query = db.StockTransfers.AsNoTracking().AsSplitQuery().Where(t => t.FromBranchId == branchId || t.ToBranchId == branchId);
        if (openOnly)
        {
            query = query.Where(t => (t.Status != StockTransferStatus.Completed && t.Status != StockTransferStatus.Cancelled)
                || t.Problem != StockTransferProblem.None);
        }

        return await query.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).Take(take).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, string?>> NumbersAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string?>();
        }

        var wanted = ids.ToList();
        return await db.StockTransfers.AsNoTracking().IgnoreAutoIncludes().Where(t => wanted.Contains(t.Id))
            .Select(t => new { t.Id, t.Number })
            .ToDictionaryAsync(t => t.Id, t => t.Number, cancellationToken);
    }

    public void Add(StockTransfer transfer) => db.StockTransfers.Add(transfer);

    public void Remove(StockTransfer draft) => db.StockTransfers.Remove(draft);
}
