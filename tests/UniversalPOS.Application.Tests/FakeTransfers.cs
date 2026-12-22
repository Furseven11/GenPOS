using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Tests;

/// <summary>Stock transfers (Sprint 13).</summary>
internal sealed partial class FakeStore : IStockTransferRepository
{
    public List<StockTransfer> Transfers { get; } = [];

    /// <summary>True once "an upload was tried", so cancelling needs the server.</summary>
    public bool UploadTried { get; set; }

    public Task<bool> WasTriedAsync(string eventType, Guid aggregateId, CancellationToken cancellationToken = default) => Task.FromResult(UploadTried);

    Task<StockTransfer?> IStockTransferRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Transfers.FirstOrDefault(t => t.Id == id));

    Task<IReadOnlyList<StockTransfer>> IStockTransferRepository.ListAsync(Guid branchId, bool openOnly, int take, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockTransfer>>(Transfers
            .Where(t => t.FromBranchId == branchId || t.ToBranchId == branchId)
            .Where(t => !openOnly || t.Problem != StockTransferProblem.None
                        || t.Status is not (StockTransferStatus.Completed or StockTransferStatus.Cancelled))
            .OrderByDescending(t => t.CreatedAt).Take(take).ToList());

    Task<IReadOnlyDictionary<Guid, string?>> IStockTransferRepository.NumbersAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string?>>(Transfers.Where(t => ids.Contains(t.Id)).ToDictionary(t => t.Id, t => t.Number));

    public void Add(StockTransfer transfer) => Stage(() => Transfers.Add(transfer));

    public void Remove(StockTransfer draft) => Stage(() => Transfers.Remove(draft));
}

/// <summary>The server's answer to "cancel this transfer".</summary>
internal sealed class FakeTransferApi : ICloudTransferApi
{
    public CloudRequestException? FailWith { get; set; }

    public Guid? EarlierEntry { get; set; }

    public Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PullResponse("transfers", after, false, []));

    public Task<CancelTransferResponse> CancelAsync(Guid transferId, CancelTransferRequest request, CancellationToken cancellationToken = default) =>
        FailWith is null ? Task.FromResult(new CancelTransferResponse(EarlierEntry ?? request.EntryId)) : throw FailWith;
}
