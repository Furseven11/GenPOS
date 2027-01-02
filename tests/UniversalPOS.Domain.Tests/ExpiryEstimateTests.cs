using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Domain.Tests;

public sealed class ExpiryEstimateTests
{
    private static readonly TimeZoneInfo Manila = TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");
    private readonly List<(DateTimeOffset At, decimal Delta)> _moves = [];
    private readonly List<ExpiryLot> _lots = [];

    private static DateTimeOffset At(int month, int day, int hour = 10) => new DateTimeOffset(2027, month, day, hour, 0, 0, TimeSpan.FromHours(8)).ToUniversalTime();

    private Guid Receive(DateTimeOffset at, decimal quantity, DateOnly? expires)
    {
        _moves.Add((at, quantity));
        return expires is { } e ? Date(at, quantity, e) : Guid.Empty;
    }

    private Guid Date(DateTimeOffset at, decimal quantity, DateOnly expires)
    {
        var lot = new ExpiryLot(Guid.NewGuid(), expires, quantity, at);
        _lots.Add(lot);
        return lot.Id;
    }

    private void Sell(DateTimeOffset at, decimal quantity) => _moves.Add((at, -quantity));

    private void Close(Guid id, DateTimeOffset at) => _lots[_lots.FindIndex(l => l.Id == id)] = _lots.Single(l => l.Id == id) with { ClosedAt = at };

    private ExpiryLeft Work(DateOnly today) =>
        ExpiryEstimate.Work(_lots, _moves.Sum(m => m.Delta), t => _moves.Where(m => m.At > t).Sum(m => m.Delta), today, Manila);

    [Fact]
    public void The_oldest_date_is_sold_first()
    {
        var feb = Receive(At(1, 1), 10, new(2027, 2, 28));
        var jan = Receive(At(1, 2), 5, new(2027, 1, 31));
        Sell(At(1, 3), 7);

        var left = Work(new(2027, 1, 4));

        Assert.Equal(0, left.Left[jan]);
        Assert.Equal(8, left.Left[feb]);
        Assert.Equal(0, left.Undated);
    }

    [Fact]
    public void Stock_without_a_date_is_sold_before_dated_stock()
    {
        Receive(At(1, 1), 6, null);
        var jan = Receive(At(1, 2), 5, new(2027, 1, 31));
        Sell(At(1, 3), 4);

        var left = Work(new(2027, 1, 4));

        Assert.Equal(5, left.Left[jan]);
        Assert.Equal(2, left.Undated);
    }

    [Fact]
    public void What_expired_stays_on_the_shelf_until_it_is_taken_out()
    {
        var jan = Receive(At(1, 1), 5, new(2027, 1, 31));
        var mar = Receive(At(1, 1), 10, new(2027, 3, 31));
        Sell(At(1, 20), 2);
        Assert.Equal(3, Work(new(2027, 1, 31)).Left[jan]); // still sold on its last day

        Sell(At(2, 2), 6);
        var left = Work(new(2027, 2, 3));
        Assert.Equal(3, left.Left[jan]);
        Assert.Equal(4, left.Left[mar]);

        _moves.Add((At(2, 4), -3));
        Close(jan, At(2, 4));
        left = Work(new(2027, 2, 5));
        Assert.Equal(4, left.Left[mar]);
        Assert.False(left.Left.ContainsKey(jan));
    }

    [Fact]
    public void The_last_day_ends_at_midnight_of_the_store()
    {
        var jan = Receive(At(1, 1), 5, new(2027, 1, 31));
        Receive(At(1, 1), 5, new(2027, 3, 31));
        Sell(At(1, 31, 23), 1); // Jan 31, 11 PM in Manila
        Sell(At(2, 1, 1), 1);   // still Jan 31 in UTC, already Feb 1 in Manila

        Assert.Equal(4, Work(new(2027, 2, 1)).Left[jan]);
    }

    [Fact]
    public void Two_dates_expire_after_each_other()
    {
        var jan = Receive(At(1, 1), 10, new(2027, 1, 31));
        var feb = Receive(At(1, 1), 10, new(2027, 2, 28));
        Sell(At(2, 10), 5); // from February: January is expired
        var apr = Receive(At(2, 15), 10, new(2027, 4, 30));
        Sell(At(2, 20), 3);

        var left = Work(new(2027, 3, 5));

        Assert.Equal(10, left.Left[jan]);
        Assert.Equal(2, left.Left[feb]);
        Assert.Equal(10, left.Left[apr]);
    }

    [Fact]
    public void An_expired_lot_taken_out_later_still_counted_when_the_next_one_expired()
    {
        var jan = Receive(At(1, 1), 10, new(2027, 1, 31));
        var feb = Receive(At(1, 1), 10, new(2027, 2, 28));
        Sell(At(2, 10), 5);
        _moves.Add((At(3, 2), -10));
        Close(jan, At(3, 2));

        Assert.Equal(5, Work(new(2027, 3, 5)).Left[feb]);
    }

    [Fact]
    public void A_date_found_on_the_shelf_after_it_expired_counts_from_then()
    {
        Receive(At(1, 1), 20, null);
        Sell(At(2, 2), 5);
        var old = Date(At(2, 3), 4, new(2027, 1, 15));
        Sell(At(2, 4), 3);

        var left = Work(new(2027, 2, 5));

        Assert.Equal(4, left.Left[old]);
        Assert.Equal(8, left.Undated);
    }

    [Fact]
    public void Never_more_than_there_is()
    {
        var jan = Receive(At(1, 1), 5, new(2027, 1, 31));
        _moves.Add((At(2, 3), -4)); // a count found only one

        var left = Work(new(2027, 2, 5));
        Assert.Equal(1, left.Left[jan]);

        _moves.Add((At(2, 4), -3)); // sold below zero
        left = Work(new(2027, 2, 5));
        Assert.Equal(0, left.Left[jan]);
        Assert.Equal(0, left.Undated);
    }

    [Fact]
    public void A_lot_known_to_be_sold_out_needs_no_more_reading_and_changes_nothing()
    {
        var jan = Receive(At(1, 1), 10, new(2027, 1, 31));
        var feb = Receive(At(1, 1), 10, new(2027, 2, 28));
        Sell(At(1, 5), 4);
        Sell(At(2, 10), 10);
        Assert.Equal((6, 0), (Work(new(2027, 3, 5)).Left[jan], Work(new(2027, 3, 5)).Left[feb]));

        _lots[1] = _lots[1] with { UsedUp = true };

        Assert.Single(ExpiryEstimate.Moments(_lots, new(2027, 3, 5), Manila));
        Assert.Equal((6, 0), (Work(new(2027, 3, 5)).Left[jan], Work(new(2027, 3, 5)).Left[feb]));
    }
}
