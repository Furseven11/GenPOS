using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>Stock of this store from the server, and its short messages (docs/SPRINT-20.md). A server from before it answers 404.</summary>
public interface ICloudStockApi
{
    Task<StockPullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default);

    Task<StockTotalsResponse> TotalsAsync(CancellationToken cancellationToken = default);

    Task<StoreTillsResponse> TillsAsync(CancellationToken cancellationToken = default);

    /// <summary>Waits on the server up to 20 seconds for something new.</summary>
    Task<ChangesResponse> WaitForChangesAsync(string? token, CancellationToken cancellationToken = default);
}

/// <summary>
/// Decides who gets the last piece (docs/SPRINT-21.md). One decider per store, so two tills are never both told yes: the server now, a
/// main till on the store's Wi-Fi later.
/// </summary>
public interface ILastPieceDecider
{
    Task<StockHoldResponse> HoldAsync(StockHoldRequest request, CancellationToken cancellationToken = default);

    Task<LastPieceRules> SetRulesAsync(SetLastPieceRulesRequest request, CancellationToken cancellationToken = default);
}

/// <summary>A downloaded stock change, low-stock level or expiration date that waits for its product: one of the three.</summary>
public sealed record WaitingStock(StockMovementDto? Movement, StockLevelDto? Level, StockExpiryDto? Expiry = null)
{
    /// <summary>One waiting place per change, and per level of a product in a service.</summary>
    public Guid Key => Movement?.Id ?? Expiry?.Id ?? LevelKey(Level!);

    public Guid ProductId => Movement?.ProductId ?? Expiry?.ProductId ?? Level!.ProductId;

    public static Guid LevelKey(StockLevelDto level)
    {
        ArgumentNullException.ThrowIfNull(level);
        var bytes = level.ProductId.ToByteArray();
        bytes[15] ^= Enum.TryParse<BusinessArea>(level.Area, out var area) ? (byte)((int)area << 4) : (byte)0;
        return new Guid(bytes);
    }
}

/// <summary>What is already on this device about some movements, read in one go.</summary>
/// <param name="Movements">Known changes and the service they are filed under here.</param>
/// <param name="BaseUnits">Known products and their base unit.</param>
/// <param name="Areas">The services that use these products.</param>
/// <param name="Balances">Tracked: changes to them are saved with the transaction.</param>
public sealed record StockOnDevice(IReadOnlyDictionary<Guid, BusinessArea> Movements, IReadOnlyDictionary<Guid, Guid> BaseUnits, IReadOnlySet<Guid> Units,
    Dictionary<(Guid ProductId, BusinessArea Area), StockBalance> Balances, IReadOnlyDictionary<Guid, BusinessArea> Areas);

/// <summary>Local tables of the shared stock. Everything that writes runs inside the unit of work.</summary>
public interface ISharedStockStore
{
    Task<long> CursorAsync(string stream, CancellationToken cancellationToken = default);

    Task SetCursorAsync(string stream, long cursor, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<StockOnDevice> LoadAsync(Guid branchId, IReadOnlyCollection<Guid> movementIds, IReadOnlyCollection<Guid> productIds, IReadOnlyCollection<Guid> unitIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WaitingStock>> WaitingAsync(int max, CancellationToken cancellationToken = default);

    Task<int> CountWaitingAsync(CancellationToken cancellationToken = default);

    /// <summary>Keeps it until its product arrives; a newer level of the same product takes the older one's place.</summary>
    Task WaitAsync(WaitingStock item, string reason, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task DoneAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>Files a known change under the service the server has it in (docs/SPRINT-39.md). Quantity and cost never change.</summary>
    Task MoveAsync(Guid movementId, BusinessArea area, CancellationToken cancellationToken = default);

    /// <summary>The ledger of this store added up per product and service, for the check against the server.</summary>
    Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Area), StockTotalDto>> LedgerTotalsAsync(Guid branchId, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Area), StockTotalDto>> BalanceTotalsAsync(Guid branchId, CancellationToken cancellationToken = default);
}
