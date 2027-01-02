using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Adds stock changes of the store's other devices to this device's ledger (docs/SPRINT-20.md). Each one is added once, by its id,
/// wherever it came from, and keeps the device and person that made it. Nothing is written to the outbox: every device uploads only
/// its own changes. Knows nothing about the cloud, so a later way to bring the records (the store's own Wi-Fi) can use it as it is.
/// </summary>
public sealed class SharedStockApplier(ISharedStockStore store, IStockRepository stock, IStockExpiryRepository expiries, IDeliveryRepository deliveries, IIdGenerator ids,
    IClock clock, Catalog.BusinessAreas services)
{
    /// <summary>Inside a unit of work. Records whose product isn't here yet are kept and tried again.</summary>
    /// <returns>How many movements were new here.</returns>
    public async Task<int> ApplyAsync(Guid tenantId, Guid branchId, IReadOnlyList<StockMovementDto> movements, IReadOnlyList<StockCostDto> costs,
        IReadOnlyList<StockLevelDto> levels, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(movements);
        ArgumentNullException.ThrowIfNull(costs);
        ArgumentNullException.ThrowIfNull(levels);
        var now = clock.UtcNow;
        var here = await store.LoadAsync(branchId, movements.Select(m => m.Id).ToList(),
            movements.Select(m => m.ProductId).Concat(costs.Select(c => c.ProductId)).Concat(levels.Select(l => l.ProductId)).Distinct().ToList(),
            movements.Where(m => m.UnitId is not null).Select(m => m.UnitId!.Value).Distinct().ToList(), ct);
        var active = await services.ActiveAsync(tenantId, ct);
        var seen = here.Movements.Keys.ToHashSet();
        var done = new List<Guid>();
        var added = 0;
        foreach (var m in movements)
        {
            if (!seen.Add(m.Id))
            {
                await FollowServerAsync(m);
                done.Add(m.Id);
                continue;
            }

            if (!here.BaseUnits.TryGetValue(m.ProductId, out var baseUnit))
            {
                await store.WaitAsync(new WaitingStock(m, null), "Waiting for its product.", now, ct);
                continue;
            }

            StockMovement movement;
            var area = AreaOf(m.ProductId, m.Area);
            try
            {
                movement = ToMovement(tenantId, branchId, m, area, here.Units.Contains(m.UnitId ?? Guid.Empty) ? m.UnitId!.Value : baseUnit);
            }
            catch (DomainException ex)
            {
                await store.WaitAsync(new WaitingStock(m, null), ex.Message, now, ct); // e.g. a kind of movement this version doesn't know
                continue;
            }

            Balance(m.ProductId, area).ApplyRemote(movement, now);
            stock.Add(movement);
            done.Add(m.Id);
            added++;
        }

        foreach (var cost in costs)
        {
            if (here.Areas.ContainsKey(cost.ProductId) && here.Balances.TryGetValue((cost.ProductId, AreaOf(cost.ProductId, cost.Area)), out var balance))
            {
                balance.AdoptCost(new Money(cost.AverageCost), now);
            }
        }

        foreach (var level in levels)
        {
            if (!here.BaseUnits.ContainsKey(level.ProductId))
            {
                await store.WaitAsync(new WaitingStock(null, level), "Waiting for its product.", now, ct);
                continue;
            }

            var balance = Balance(level.ProductId, AreaOf(level.ProductId, level.Area));
            if (balance.ReorderLevel.Value != level.ReorderLevel)
            {
                balance.SetReorderLevel(new Quantity(level.ReorderLevel), now);
            }

            done.Add(WaitingStock.LevelKey(level));
        }

        await store.DoneAsync(done, ct);
        return added;

        // A server from before services say nothing: the product's own service then.
        BusinessArea AreaOf(Guid productId, string? area) => Enum.TryParse<BusinessArea>(area, out var one) && ServiceRules.IsOne(one) ? one
            : ServiceRules.Home(here.Areas.GetValueOrDefault(productId, BusinessArea.Store), active);

        // Both sides gave the older changes a service by the same rule, but the product may have been different here at that moment.
        async Task FollowServerAsync(StockMovementDto m)
        {
            if (!here.Movements.TryGetValue(m.Id, out var mine) || !Enum.TryParse<BusinessArea>(m.Area, out var right) || !ServiceRules.IsOne(right) || right == mine)
            {
                return;
            }

            var (from, to, delta) = (Balance(m.ProductId, mine), Balance(m.ProductId, right), new Quantity(m.QuantityDelta));
            await store.MoveAsync(m.Id, right, ct);
            from.Shift(delta, joins: false, now);
            to.Shift(delta, joins: true, now);
            if (to.AverageCost == Money.Zero)
            {
                to.AdoptCost(from.AverageCost, now);
            }

            if (from.MovementCount == 0 && from.ReorderLevel > Quantity.Zero && to.ReorderLevel == Quantity.Zero)
            {
                to.SetReorderLevel(from.ReorderLevel, now);
                from.SetReorderLevel(Quantity.Zero, now);
            }
        }

        StockBalance Balance(Guid productId, BusinessArea area)
        {
            if (!here.Balances.TryGetValue((productId, area), out var balance))
            {
                here.Balances[(productId, area)] = balance = new StockBalance(ids.NewId(), tenantId, branchId, productId, area, now);
                stock.Add(balance);
            }

            return balance;
        }
    }

    /// <summary>Expiration dates written down or closed on another counter or the portal (docs/SPRINT-51.md). Inside a unit of work.</summary>
    public async Task ApplyExpiriesAsync(Guid tenantId, Guid branchId, IReadOnlyList<StockExpiryDto> dates, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dates);
        if (dates.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        var here = await store.LoadAsync(branchId, [], dates.Select(d => d.ProductId).Distinct().ToList(), [], ct);
        var done = new List<Guid>();
        foreach (var d in dates)
        {
            if (await expiries.GetAsync(d.Id, ct) is { } known)
            {
                if (d.ClosedAt is { } closed)
                {
                    known.Close(closed.ToUniversalTime());
                }

                done.Add(d.Id);
                continue;
            }

            if (!here.BaseUnits.ContainsKey(d.ProductId))
            {
                await store.WaitAsync(new WaitingStock(null, null, d), "Waiting for its product.", now, ct);
                continue;
            }

            try
            {
                expiries.Add(new StockExpiry(d.Id, tenantId, branchId, d.ProductId, Enum.TryParse<BusinessArea>(d.Area, out var area) ? area : BusinessArea.Store, d.ExpiresOn,
                    new Quantity(d.Quantity), d.MovementId, d.DocumentId, d.CreatedAt.ToUniversalTime(), d.ClosedAt?.ToUniversalTime()));
                done.Add(d.Id);
            }
            catch (DomainException ex)
            {
                await store.WaitAsync(new WaitingStock(null, null, d), ex.Message, now, ct);
            }
        }

        await store.DoneAsync(done, ct);
    }

    /// <summary>Deliveries of the whole branch for the Delivery report (docs/SPRINT-54.md). Inside a unit of work.</summary>
    public async Task ApplyDeliveriesAsync(Guid tenantId, Guid branchId, IReadOnlyList<StockDeliveryDto> received, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(received);
        foreach (var part in received.Chunk(500))
        {
            var here = await deliveries.CopiesAsync(part.Select(d => d.Id).ToList(), ct);
            foreach (var d in part)
            {
                if (!here.TryGetValue(d.Id, out var copy))
                {
                    deliveries.Add(copy = new BranchDelivery(d.Id, tenantId, branchId));
                }

                copy.Receive(d.DeviceId, d.Counter, d.Number, d.Supplier, d.Reference, d.Notes, Enum.TryParse<BusinessArea>(d.Area, out var area) ? area : BusinessArea.Store, d.ReceivedAt);
                copy.Settle(d.SupplierId, new Money(d.Total), d.Owed is { } owed ? new Money(owed) : null, d.DueOn, d.CancelledAt);
            }
        }
    }

    private static StockMovement ToMovement(Guid tenantId, Guid branchId, StockMovementDto m, BusinessArea area, Guid unitId)
    {
        if (!Enum.TryParse<StockMovementType>(m.Type, out var type))
        {
            throw new DomainException($"This app version doesn't know the stock change \"{m.Type}\". Update the app.");
        }

        var inUnit = unitId == m.UnitId && m.QuantityEntered is { } entered ? entered : Math.Abs(m.QuantityDelta);
        return new StockMovement(m.Id, tenantId, branchId, m.DeviceId, m.UserId, m.ProductId, area, type, new Quantity(m.QuantityDelta), unitId, new Quantity(inUnit),
            new Money(m.UnitCost), m.DocumentId, Enum.TryParse<AdjustmentReason>(m.Reason, out var reason) ? reason : null, m.ReversalOfId,
            m.OccurredAt.ToUniversalTime());
    }

    /// <summary>Corrects a stock number that no longer equals this device's own ledger. Inside a unit of work.</summary>
    public async Task<int> RebuildAsync(Guid branchId, CancellationToken ct = default)
    {
        var ledger = await store.LedgerTotalsAsync(branchId, ct);
        var balances = await store.BalanceTotalsAsync(branchId, ct);
        var wrong = balances.Where(b => ledger.GetValueOrDefault(b.Key) is var l
            && ((l?.OnHand ?? 0m) != b.Value.OnHand || (l?.MovementCount ?? 0) != b.Value.MovementCount)).Select(b => b.Key).ToList();
        foreach (var key in wrong)
        {
            var right = ledger.GetValueOrDefault(key);
            var balance = await stock.GetBalanceAsync(branchId, key.ProductId, key.Area, ct);
            balance?.Rebuild(new Quantity(right?.OnHand ?? 0m), right?.MovementCount ?? 0, clock.UtcNow);
        }

        return wrong.Count;
    }
}
