using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Inventory;

/// <param name="Left">Base units that may still be on the shelf.</param>
internal sealed record ExpiryOnShelf(StockExpiry Lot, decimal Left);

/// <summary>
/// Writes expiration dates and works out what is left of each (docs/SPRINT-51.md). Used inside the unit of work of the change that causes them, so a
/// delivery and its dates are saved and uploaded together.
/// </summary>
public sealed class ExpiryBook(IStockExpiryRepository expiries, IStockRepository stock, IBranchRepository branches, IOutboxWriter outbox, IIdGenerator ids, IClock clock)
{
    internal async Task<TimeZoneInfo> ZoneAsync(Guid branchId, CancellationToken ct) => StoreTime.Zone((await branches.GetAsync(branchId, ct))?.TimeZone);

    internal async Task<DateOnly> TodayAsync(Guid branchId, CancellationToken ct) => ExpiryEstimate.Today(clock.UtcNow, await ZoneAsync(branchId, ct));

    /// <summary>Goods that come in must still be good for a day at least; a date picked by mistake is usually today's.</summary>
    internal static void CheckComingIn(string name, DateOnly date, DateOnly today)
    {
        if (date <= today || !StockExpiry.IsPossible(date))
        {
            throw new ValidationException(string.Create(CultureInfo.CurrentCulture, $"{name}: the expiration date {date:MMM d, yyyy} is not in the future. Check the pack."));
        }
    }

    internal async Task AddAsync(Guid tenantId, Guid branchId, Guid productId, BusinessArea area, DateOnly expiresOn, Quantity quantity, Guid? movementId, Guid? documentId,
        DateTimeOffset now, CancellationToken ct)
    {
        StockExpiry lot;
        try
        {
            lot = new StockExpiry(ids.NewId(), tenantId, branchId, productId, area, expiresOn, quantity, movementId, documentId, now);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        expiries.Add(lot);
        await SendAsync(lot, ct);
    }

    internal async Task CloseAsync(StockExpiry lot, DateTimeOffset now, CancellationToken ct)
    {
        if (lot.IsOpen)
        {
            lot.Close(now);
            await SendAsync(lot, ct);
        }
    }

    internal async Task CloseOfDocumentAsync(Guid documentId, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var lot in await expiries.ListByDocumentAsync(documentId, ct))
        {
            await CloseAsync(lot, now, ct);
        }
    }

    /// <summary>
    /// Goods corrected out of stock as expired: the oldest expired dates go first. Call it before the stock changes. What stays of a date that only
    /// partly left is written down again.
    /// </summary>
    internal async Task TakeExpiredAsync(Guid tenantId, Guid branchId, Guid productId, BusinessArea area, decimal quantity, DateTimeOffset now, CancellationToken ct)
    {
        var today = await TodayAsync(branchId, ct);
        var (lots, _) = await OfAsync(branchId, productId, area, ct);
        foreach (var (lot, left) in lots.Where(l => l.Left > 0 && ExpiryEstimate.IsExpired(l.Lot.ExpiresOn, today)).OrderBy(l => l.Lot.ExpiresOn).ThenBy(l => l.Lot.CreatedAt))
        {
            if (quantity <= 0)
            {
                return;
            }

            await CloseAsync(await expiries.GetAsync(lot.Id, ct) ?? lot, now, ct);
            if (left > quantity)
            {
                await AddAsync(tenantId, branchId, productId, area, lot.ExpiresOn, new Quantity(left - quantity), null, null, now, ct);
            }

            quantity -= left;
        }
    }

    /// <summary>One item in one service: every open date with what is left of it, oldest first, and how much has no date.</summary>
    internal async Task<(IReadOnlyList<ExpiryOnShelf> Lots, decimal Undated)> OfAsync(Guid branchId, Guid productId, BusinessArea area, CancellationToken ct)
    {
        var all = await WorkAsync(branchId, [productId], ct);
        if (all.TryGetValue((productId, area), out var found))
        {
            return found;
        }

        var onHand = (await stock.ListBalancesAsync(branchId, [productId], ct)).FirstOrDefault(b => b.Area == area)?.OnHand.Value ?? 0;
        return ([], Math.Max(0, onHand));
    }

    /// <summary>Only items and services that have a date.</summary>
    internal async Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Area), (IReadOnlyList<ExpiryOnShelf> Lots, decimal Undated)>> WorkAsync(Guid branchId,
        IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        var result = new Dictionary<(Guid, BusinessArea), (IReadOnlyList<ExpiryOnShelf>, decimal)>();
        var open = productIds.Count == 0 ? [] : await expiries.ListOpenAsync(branchId, productIds, ct);
        if (open.Count == 0)
        {
            return result;
        }

        var zone = await ZoneAsync(branchId, ct);
        var today = ExpiryEstimate.Today(clock.UtcNow, zone);
        var expired = open.Where(l => ExpiryEstimate.IsExpired(l.ExpiresOn, today)).ToList();
        var past = expired.Count == 0 ? [] : await expiries.ListPastAsync(branchId, expired.Select(l => l.ProductId).Distinct().ToList(),
            expired.Min(l => ExpiryEstimate.StoppedAt(Lot(l), zone)), expired.Min(l => l.ExpiresOn), ct);
        var onHand = (await stock.ListBalancesAsync(branchId, open.Select(l => l.ProductId).Distinct().ToList(), ct)).ToDictionary(b => (b.ProductId, b.Area), b => b.OnHand.Value);
        var others = past.ToLookup(l => (l.ProductId, l.Area));
        foreach (var item in open.GroupBy(l => (l.ProductId, l.Area)))
        {
            var lots = item.Concat(others[item.Key]).Select(Lot).ToList();
            var changed = new Dictionary<DateTimeOffset, decimal>();
            foreach (var moment in ExpiryEstimate.Moments(lots, today, zone))
            {
                changed[moment] = await expiries.ChangedSinceAsync(branchId, item.Key.ProductId, item.Key.Area, moment, ct);
            }

            var left = ExpiryEstimate.Work(lots, onHand.GetValueOrDefault(item.Key), at => changed[at], today, zone);
            result[item.Key] = (item.OrderBy(l => l.ExpiresOn).ThenBy(l => l.CreatedAt).Select(l => new ExpiryOnShelf(l, left.Left[l.Id])).ToList(), left.Undated);
        }

        return result;
    }

    private static ExpiryLot Lot(StockExpiry l) => new(l.Id, l.ExpiresOn, l.Quantity.Value, l.CreatedAt, l.ClosedAt, l.UsedUp);

    /// <summary>Always the whole record, so the server can take the two messages about one date in any order.</summary>
    private Task SendAsync(StockExpiry l, CancellationToken ct) => outbox.EnqueueAsync(InventoryEvents.ExpirySaved, "stock_expiry", l.Id, new
    {
        l.Id, l.TenantId, l.BranchId, l.ProductId, Area = l.Area.ToString(), ExpiresOn = l.ExpiresOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Quantity = l.Quantity.Value, l.MovementId, l.DocumentId, l.CreatedAt, l.ClosedAt,
    }, ct);
}
