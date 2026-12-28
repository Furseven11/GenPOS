using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Adds stock changes of the store's other devices to this device's ledger (docs/SPRINT-20.md). Each one is added once, by its id,
/// wherever it came from, and keeps the device and person that made it. Nothing is written to the outbox: every device uploads only
/// its own changes. Knows nothing about the cloud, so a later way to bring the records (the store's own Wi-Fi) can use it as it is.
/// </summary>
public sealed class SharedStockApplier(ISharedStockStore store, IStockRepository stock, IIdGenerator ids, IClock clock)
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
        var seen = here.Movements.ToHashSet();
        var done = new List<Guid>();
        var added = 0;
        foreach (var m in movements)
        {
            if (!seen.Add(m.Id))
            {
                done.Add(m.Id);
                continue;
            }

            if (!here.BaseUnits.TryGetValue(m.ProductId, out var baseUnit))
            {
                await store.WaitAsync(new WaitingStock(m, null), "Waiting for its product.", now, ct);
                continue;
            }

            StockMovement movement;
            try
            {
                movement = ToMovement(tenantId, branchId, m, here.Units.Contains(m.UnitId ?? Guid.Empty) ? m.UnitId!.Value : baseUnit);
            }
            catch (DomainException ex)
            {
                await store.WaitAsync(new WaitingStock(m, null), ex.Message, now, ct); // e.g. a kind of movement this version doesn't know
                continue;
            }

            Balance(m.ProductId).ApplyRemote(movement, now);
            stock.Add(movement);
            done.Add(m.Id);
            added++;
        }

        foreach (var cost in costs)
        {
            if (here.Balances.TryGetValue(cost.ProductId, out var balance))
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

            var balance = Balance(level.ProductId);
            if (balance.ReorderLevel.Value != level.ReorderLevel)
            {
                balance.SetReorderLevel(new Quantity(level.ReorderLevel), now);
            }

            done.Add(level.ProductId);
        }

        await store.DoneAsync(done, ct);
        return added;

        StockBalance Balance(Guid productId)
        {
            if (!here.Balances.TryGetValue(productId, out var balance))
            {
                here.Balances[productId] = balance = new StockBalance(ids.NewId(), tenantId, branchId, productId, now);
                stock.Add(balance);
            }

            return balance;
        }
    }

    private static StockMovement ToMovement(Guid tenantId, Guid branchId, StockMovementDto m, Guid unitId)
    {
        if (!Enum.TryParse<StockMovementType>(m.Type, out var type))
        {
            throw new DomainException($"This app version doesn't know the stock change \"{m.Type}\". Update the app.");
        }

        var inUnit = unitId == m.UnitId && m.QuantityEntered is { } entered ? entered : Math.Abs(m.QuantityDelta);
        return new StockMovement(m.Id, tenantId, branchId, m.DeviceId, m.UserId, m.ProductId, type, new Quantity(m.QuantityDelta), unitId, new Quantity(inUnit),
            new Money(m.UnitCost), m.DocumentId, Enum.TryParse<AdjustmentReason>(m.Reason, out var reason) ? reason : null, m.ReversalOfId,
            m.OccurredAt.ToUniversalTime());
    }

    /// <summary>Corrects a stock number that no longer equals this device's own ledger. Inside a unit of work.</summary>
    public async Task<int> RebuildAsync(Guid branchId, CancellationToken ct = default)
    {
        var ledger = await store.LedgerTotalsAsync(branchId, ct);
        var balances = await store.BalanceTotalsAsync(branchId, ct);
        var wrong = balances.Values.Where(b => ledger.GetValueOrDefault(b.ProductId) is var l
            && ((l?.OnHand ?? 0m) != b.OnHand || (l?.MovementCount ?? 0) != b.MovementCount)).ToList();
        foreach (var b in wrong)
        {
            var right = ledger.GetValueOrDefault(b.ProductId);
            var balance = await stock.GetBalanceAsync(branchId, b.ProductId, ct);
            balance?.Rebuild(new Quantity(right?.OnHand ?? 0m), right?.MovementCount ?? 0, clock.UtcNow);
        }

        return wrong.Count;
    }
}
