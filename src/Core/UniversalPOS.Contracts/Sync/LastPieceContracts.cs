namespace UniversalPOS.Contracts.Sync;

/// <summary>The store's last-piece check (docs/SPRINT-21.md). Kept on the server, because all tills of the store must follow it.</summary>
/// <param name="AlmostOut">A till asks first when a sale would leave fewer than this many (base units).</param>
/// <param name="OfflineNeedsManager">What a till without internet does with an item that is almost out: false = warn and sell.</param>
public sealed record LastPieceRules(bool Enabled, decimal AlmostOut, bool OfflineNeedsManager)
{
    public const decimal MaxAlmostOut = 10_000m;

    public static LastPieceRules Off { get; } = new(false, 5m, false);
}

/// <summary>Body of <c>PUT /api/sync/last-piece</c>.</summary>
/// <param name="UserId">Who changed it on the till.</param>
public sealed record SetLastPieceRulesRequest(bool Enabled, decimal AlmostOut, bool OfflineNeedsManager, Guid UserId);

/// <param name="Quantity">In the product's base unit.</param>
/// <param name="Area">The service that sells it (docs/SPRINT-39.md); null from an app before 0.42.0.</param>
public sealed record StockHoldItem(Guid ProductId, decimal Quantity, string? Area = null);

/// <summary>Something sold on this till that the server may not have in its stock yet.</summary>
public sealed record SoldPiece(Guid MovementId, Guid ProductId, decimal Quantity, string? Area = null);

/// <summary>
/// Body of <c>PUT /api/sync/holds</c>: everything that is almost out and in this till's cart now. It takes the place of what the till
/// held before, so an empty list lets go of everything and asking twice changes nothing.
/// </summary>
/// <param name="OrderId">The accepted QR order that is being paid: what it holds is for this sale.</param>
public sealed record StockHoldRequest(IReadOnlyList<StockHoldItem> Items, IReadOnlyList<SoldPiece> Sold, Guid? OrderId = null)
{
    public const int MaxItems = 200;
    public const int MaxSold = 500;
}

/// <param name="Available">What this till can sell: the store's stock without what other tills hold. Below zero is possible.</param>
/// <param name="HeldByOthers">In the carts of other tills now.</param>
/// <param name="HeldBy">The name of one of those tills.</param>
public sealed record StockHoldAnswer(Guid ProductId, decimal Available, decimal HeldByOthers, string? HeldBy);

/// <param name="Items">One answer per asked product that the store has stock records of.</param>
/// <param name="Filed">Sold pieces that are in the store's stock now; the till need not send them again.</param>
public sealed record StockHoldResponse(IReadOnlyList<StockHoldAnswer> Items, IReadOnlyList<Guid> Filed);
