using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 37: stock transfers made on the portal. They join the counters' own log (sync.transfer_events) and stock log, so every
// counter of both branches downloads them like any other transfer. Always scoped to one business.

public sealed record PortalOnHand(decimal OnHand, decimal AverageCost);

/// <summary>Everything a step is decided on, read while nothing else can be filed for the business.</summary>
/// <param name="Log">What happened to the transfer so far, oldest first; empty for a new one.</param>
/// <param name="Waiting">A counter uploaded something about this transfer that is not filed yet.</param>
/// <param name="SentHere">Transfers of the business that were sent from the portal, for the next number.</param>
/// <param name="Stock">Stock now, at the branch whose stock this step changes.</param>
public sealed record PortalTransferState(IReadOnlyList<PortalTransferEvent> Log, bool Waiting, int SentHere, IReadOnlyDictionary<(Guid ProductId, BusinessArea Service), PortalOnHand> Stock);

/// <param name="Movements">Stock changes of one branch; empty when only the transfer itself changes (a loss).</param>
/// <param name="Units">What happens to the units with serial numbers at that branch.</param>
public sealed record PortalTransferStep(CloudTransferEvent Event, IReadOnlyList<StockMovement> Movements, PortalSerialWrite Units);

public interface IPortalTransferStore
{
    /// <summary>One transfer's log, oldest first; empty when it is not of this business.</summary>
    Task<IReadOnlyList<PortalTransferEvent>> LogAsync(Guid tenantId, Guid transferId, CancellationToken cancellationToken = default);

    /// <summary>What a branch has in stock now, by product and service.</summary>
    Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Service), PortalOnHand>> OnHandAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves one step with its stock changes, all or nothing. <paramref name="decide"/> runs under the business's locks, so what it
    /// checks can't change before it is saved; what it throws leaves everything as it was.
    /// </summary>
    /// <param name="eventId">Made with the form: the same form sent twice is saved once.</param>
    /// <param name="stockStoreId">The branch whose stock the step may change.</param>
    /// <returns>False when this event was already there.</returns>
    Task<bool> SaveAsync(Guid tenantId, Guid transferId, Guid eventId, Guid stockStoreId, Func<PortalTransferState, PortalTransferStep> decide,
        CancellationToken cancellationToken = default);
}
