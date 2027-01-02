namespace UniversalPOS.Domain.Inventory;

/// <param name="UsedUp">Known to be sold out before it expired: nothing of it is left.</param>
public sealed record ExpiryLot(Guid Id, DateOnly ExpiresOn, decimal Quantity, DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt = null, bool UsedUp = false);

/// <param name="Left">Base units of each open lot that may still be on the shelf.</param>
/// <param name="Undated">Base units in stock without a date.</param>
public sealed record ExpiryLeft(IReadOnlyDictionary<Guid, decimal> Left, decimal Undated);

/// <summary>
/// How much of each date may still be on the shelf (docs/SPRINT-51.md). Nobody scans a date when selling, so it is an estimate: stock without a date
/// is sold first, then the oldest date. What was left on the day a lot expired stays there until it is taken out, because from then on the cashier
/// checks the pack and sells only good ones. The same rule runs on the counters and on the server. One item, one service.
/// </summary>
public static class ExpiryEstimate
{
    public static bool IsExpired(DateOnly expiresOn, DateOnly today) => expiresOn < today;

    public static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    /// <summary>From this moment on nothing of an expired lot is sold any more: the end of its last day, or when it was written down if that is later.</summary>
    public static DateTimeOffset StoppedAt(ExpiryLot lot, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(lot);
        ArgumentNullException.ThrowIfNull(zone);
        var midnight = lot.ExpiresOn.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var end = new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
        return end > lot.CreatedAt ? end : lot.CreatedAt;
    }

    /// <summary>The moments for which <see cref="Work"/> needs to know how much the stock changed since.</summary>
    public static IReadOnlyList<DateTimeOffset> Moments(IReadOnlyCollection<ExpiryLot> lots, DateOnly today, TimeZoneInfo zone) =>
        Stopped(lots, today, zone).Select(x => x.At).Distinct().ToList();

    /// <param name="lots">All lots of the item that are open, and the ones closed after the first open one expired.</param>
    /// <param name="onHand">In stock now.</param>
    /// <param name="changedSince">Sum of all stock changes after a moment of <see cref="Moments"/>.</param>
    public static ExpiryLeft Work(IReadOnlyCollection<ExpiryLot> lots, decimal onHand, Func<DateTimeOffset, decimal> changedSince, DateOnly today, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(lots);
        ArgumentNullException.ThrowIfNull(changedSince);
        var stays = new Dictionary<Guid, decimal>();
        foreach (var (lot, at) in Stopped(lots, today, zone))
        {
            var there = onHand - changedSince(at);
            foreach (var other in lots.Where(o => o.Id != lot.Id && o.CreatedAt <= at && (o.ClosedAt is null || o.ClosedAt > at)))
            {
                // Earlier ones keep what was left of them; later dates are still complete as long as this one was being sold.
                there -= stays.TryGetValue(other.Id, out var kept) ? kept : other.UsedUp && StoppedAt(other, zone) <= at ? 0 : other.Quantity;
            }

            stays[lot.Id] = Math.Clamp(there, 0, lot.Quantity);
        }

        var free = Math.Max(0, onHand);
        var left = new Dictionary<Guid, decimal>();
        foreach (var lot in lots.Where(l => l.ClosedAt is null).OrderBy(l => IsExpired(l.ExpiresOn, today) ? 0 : 1).ThenByDescending(l => l.ExpiresOn)
                     .ThenByDescending(l => l.CreatedAt).ThenByDescending(l => l.Id))
        {
            var most = IsExpired(lot.ExpiresOn, today) ? stays.GetValueOrDefault(lot.Id) : lot.Quantity;
            free -= left[lot.Id] = Math.Min(most, free);
        }

        return new ExpiryLeft(left, free);
    }

    /// <summary>Expired lots still open when they expired, in the order they stopped being sold.</summary>
    private static IEnumerable<(ExpiryLot Lot, DateTimeOffset At)> Stopped(IReadOnlyCollection<ExpiryLot> lots, DateOnly today, TimeZoneInfo zone) =>
        lots.Where(l => !l.UsedUp && IsExpired(l.ExpiresOn, today)).Select(l => (Lot: l, At: StoppedAt(l, zone)))
            .Where(x => x.Lot.ClosedAt is null || x.Lot.ClosedAt > x.At).OrderBy(x => x.At).ThenBy(x => x.Lot.ExpiresOn).ThenBy(x => x.Lot.CreatedAt).ThenBy(x => x.Lot.Id);
}
