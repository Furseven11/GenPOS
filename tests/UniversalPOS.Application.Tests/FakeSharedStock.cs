using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Tests;

/// <summary>No shared stock here; it is tested with the real databases (SharedStockApplierTests and the API's end-to-end tests).</summary>
internal sealed class FakeSharedStock : ISharedStockStore
{
    public Task<long> CursorAsync(string stream, CancellationToken cancellationToken = default) => Task.FromResult(0L);

    public Task SetCursorAsync(string stream, long cursor, DateTimeOffset now, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<StockOnDevice> LoadAsync(Guid branchId, IReadOnlyCollection<Guid> movementIds, IReadOnlyCollection<Guid> productIds, IReadOnlyCollection<Guid> unitIds,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<WaitingStock>> WaitingAsync(int max, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<WaitingStock>>([]);

    public Task<int> CountWaitingAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);

    public Task WaitAsync(WaitingStock item, string reason, DateTimeOffset now, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task DoneAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task MoveAsync(Guid movementId, Domain.Catalog.BusinessArea area, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<(Guid ProductId, Domain.Catalog.BusinessArea Area), StockTotalDto>> LedgerTotalsAsync(Guid branchId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<(Guid ProductId, Domain.Catalog.BusinessArea Area), StockTotalDto>> BalanceTotalsAsync(Guid branchId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
