using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>Stock transfers between stores on this device (Sprint 13), with their lines and entries.</summary>
public interface IStockTransferRepository
{
    /// <summary>Tracked: changes are saved with the unit of work.</summary>
    Task<StockTransfer?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Read-only: transfers this store sends or receives, newest first; only unfinished or flagged ones when <paramref name="openOnly"/>.</summary>
    Task<IReadOnlyList<StockTransfer>> ListAsync(Guid branchId, bool openOnly, int take, CancellationToken cancellationToken = default);

    /// <summary>Numbers by transfer id, for the item history.</summary>
    Task<IReadOnlyDictionary<Guid, string?>> NumbersAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    void Add(StockTransfer transfer);

    /// <summary>Deletes a draft (drafts never left the device).</summary>
    void Remove(StockTransfer draft);
}
