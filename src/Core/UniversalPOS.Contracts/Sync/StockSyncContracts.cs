namespace UniversalPOS.Contracts.Sync;

/// <summary>One stock change of the store, from any of its devices (docs/SPRINT-20.md). Never changes once filed.</summary>
/// <param name="Sequence">Server-issued order; the device's cursor.</param>
/// <param name="UnitId">Unit the quantity was entered in; null when the upload did not say.</param>
/// <param name="Area">The service whose stock changed (docs/SPRINT-39.md); null from a server before it.</param>
public sealed record StockMovementDto(long Sequence, Guid Id, Guid ProductId, Guid DeviceId, Guid UserId, string Type, decimal QuantityDelta,
    Guid? UnitId, decimal? QuantityEntered, decimal UnitCost, Guid? DocumentId, string? Reason, Guid? ReversalOfId, DateTimeOffset OccurredAt,
    string? Area = null);

/// <summary>The store's average cost of a product, worked out by the server from all devices' changes.</summary>
public sealed record StockCostDto(Guid ProductId, decimal AverageCost, string? Area = null);

public sealed record StockLevelDto(Guid ProductId, decimal ReorderLevel, string? Area = null);

/// <summary>An expiration date of goods in the branch (docs/SPRINT-51.md). It comes again when it is closed.</summary>
public sealed record StockExpiryDto(Guid Id, Guid ProductId, string Area, DateOnly ExpiresOn, decimal Quantity, Guid? MovementId, Guid? DocumentId,
    DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt);

/// <summary>A delivery from a supplier that the branch received, on any counter or the portal (docs/SPRINT-54.md). It comes again when it is cancelled or paid. Its
/// items are the stock changes with its id.</summary>
/// <param name="DeviceId">Null: received on the portal.</param>
/// <param name="Counter">The name of the counter.</param>
/// <param name="Owed">What is still to pay, with the supplier's oldest delivery paid first; null when nobody recorded whether it was paid.</param>
public sealed record StockDeliveryDto(Guid Id, Guid? DeviceId, string? Counter, string Number, string? Supplier, Guid? SupplierId, string? Reference, string? Notes,
    string Area, DateTimeOffset ReceivedAt, DateTimeOffset? CancelledAt, decimal Total, decimal? Owed, DateOnly? DueOn);

/// <summary>Answer to <c>GET /api/sync/pull/stock</c>. <paramref name="Costs"/> covers the products in <paramref name="Movements"/>.</summary>
/// <param name="Costs">Per product, all services together: for apps before 0.42.0.</param>
/// <param name="ServiceCosts">Per product and service; null from a server before docs/SPRINT-39.md.</param>
/// <param name="Rules">The store's last-piece check; null from a server that does not have it.</param>
/// <param name="Orders">The branch's QR orders (docs/SPRINT-48.md); null from a server that does not have them.</param>
/// <param name="Held">What accepted QR orders of the branch hold now.</param>
/// <param name="Expiries">Expiration dates written down or closed (docs/SPRINT-51.md); null from a server that does not have them.</param>
/// <param name="ExpiryDays">How many days before the date the branch wants to know.</param>
/// <param name="Deliveries">Deliveries received, cancelled or paid (docs/SPRINT-54.md); null from a server that does not have them.</param>
public sealed record StockPullResponse(long Cursor, bool HasMore, IReadOnlyList<StockMovementDto> Movements, IReadOnlyList<StockCostDto> Costs,
    IReadOnlyList<StockLevelDto> Levels, LastPieceRules? Rules = null,
    IReadOnlyList<StockCostDto>? ServiceCosts = null, IReadOnlyList<StockLevelDto>? ServiceLevels = null,
    StoreOrders.StoreOrderRulesDto? Orders = null, IReadOnlyList<StoreOrders.StoreHoldDto>? Held = null,
    IReadOnlyList<StockExpiryDto>? Expiries = null, int? ExpiryDays = null, IReadOnlyList<StockDeliveryDto>? Deliveries = null);

public sealed record StockTotalDto(Guid ProductId, decimal OnHand, long MovementCount, decimal AverageCost = 0m, string? Area = null);

/// <summary>The store's stock as the server adds it up at <paramref name="Cursor"/>; a device at the same cursor must agree.</summary>
public sealed record StockTotalsResponse(long Cursor, IReadOnlyList<StockTotalDto> Totals, IReadOnlyList<StockTotalDto>? ServiceTotals = null);

/// <summary>Another till of the store, for the check before a stock count.</summary>
public sealed record StoreTillDto(Guid DeviceId, string Name, string? AppVersion, DateTimeOffset? LastSeenAt);

public sealed record StoreTillsResponse(DateTimeOffset Now, IReadOnlyList<StoreTillDto> Tills);

/// <summary>Answer to <c>GET /api/sync/changes</c>: what to download. Carries no data.</summary>
/// <param name="Token">Send it with the next question.</param>
public sealed record ChangesResponse(string Token, bool Stock, bool Other);
