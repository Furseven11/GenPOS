using UniversalPOS.Application.Abstractions;

namespace UniversalPOS.Application.Food.SelfOrdering;

/// <summary>
/// How many orders come from one place in a short time, and which phone sent which order. A person needs longer than these limits; a
/// program does not. In memory only: closing the app starts the count again.
/// </summary>
public sealed class SelfOrderPace(IClock clock)
{
    /// <summary>Orders of one kiosk, or of all phones behind one address, in <see cref="Window"/>.</summary>
    public const int MaxOrders = 12;

    /// <summary>Orders of all phones together in <see cref="Window"/>.</summary>
    public const int MaxPhoneOrders = 40;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private const int MaxPhones = 5_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<DateTimeOffset>> _sent = [];
    private readonly Dictionary<string, Guid> _lastOrder = [];

    internal bool MaySend(string from, int most)
    {
        lock (_gate)
        {
            var now = clock.UtcNow;
            if (!_sent.TryGetValue(from, out var times))
            {
                return true;
            }

            times.RemoveAll(t => t <= now - Window || t > now);
            if (times.Count == 0)
            {
                _sent.Remove(from);
            }

            return times.Count < most;
        }
    }

    internal void Sent(params IEnumerable<string> from)
    {
        lock (_gate)
        {
            foreach (var f in from)
            {
                if (!_sent.TryGetValue(f, out var times))
                {
                    _sent[f] = times = [];
                }

                times.Add(clock.UtcNow);
            }
        }
    }

    internal Guid? LastOrderOf(string phone)
    {
        lock (_gate)
        {
            return _lastOrder.TryGetValue(phone, out var id) ? id : null;
        }
    }

    internal void Remember(string phone, Guid orderId)
    {
        lock (_gate)
        {
            if (_lastOrder.Count >= MaxPhones)
            {
                _lastOrder.Clear(); // days of customers; the limits per address and in total still hold
            }

            _lastOrder[phone] = orderId;
        }
    }
}
