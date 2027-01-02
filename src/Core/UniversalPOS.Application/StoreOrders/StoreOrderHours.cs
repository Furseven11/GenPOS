using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.StoreOrders;

/// <summary>When a branch takes QR orders and when they can be picked up. The server shows it, the counter decides by the same rule.</summary>
public static class StoreOrderHours
{
    /// <summary>The staff needs a moment to see and prepare an order.</summary>
    public const int ShortestNoticeMinutes = 15;

    private const string Philippines = "Asia/Manila";

    /// <summary>Minutes after midnight at the branch.</summary>
    public static int Now(string? timeZone, DateTimeOffset utcNow) =>
        (int)StoreTime.ToLocal(utcNow, StoreTime.Zone(string.IsNullOrWhiteSpace(timeZone) ? Philippines : timeZone)).TimeOfDay.TotalMinutes;

    /// <summary>The pick-up times of today that can still be chosen, every half hour; none when the branch takes no orders now.</summary>
    public static IReadOnlyList<int> PickUpTimes(int opensAt, int closesAt, int now)
    {
        if (now < opensAt || now >= closesAt)
        {
            return [];
        }

        const int step = StoreOrderSettings.SlotMinutes;
        var first = (now + ShortestNoticeMinutes + step - 1) / step * step;
        var times = new List<int>();
        for (var at = first; at <= closesAt; at += step)
        {
            times.Add(at);
        }

        return times;
    }

    /// <summary>The moment of a time of today at the branch.</summary>
    public static DateTimeOffset Today(string? timeZone, DateTimeOffset utcNow, int minutes)
    {
        var zone = StoreTime.Zone(string.IsNullOrWhiteSpace(timeZone) ? Philippines : timeZone);
        var local = StoreTime.Day(utcNow, zone).ToDateTime(TimeOnly.MinValue).AddMinutes(minutes);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
}
