using UniversalPOS.Application.Portal;

namespace UniversalPOS.Portal.Tests;

public sealed class PeriodTests
{
    private static readonly TimeZoneInfo Manila = PortalPeriod.Zone("Asia/Manila");

    [Fact]
    public void Today_is_midnight_to_midnight_in_Manila()
    {
        // 2026-12-22 01:30 UTC = 09:30 in Manila.
        var p = PortalPeriod.For(PortalPeriodKind.Today, new DateTimeOffset(2026, 12, 22, 1, 30, 0, TimeSpan.Zero), Manila);
        p.From.ShouldBe(new DateTimeOffset(2026, 12, 21, 16, 0, 0, TimeSpan.Zero));
        p.To.ShouldBe(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero));
        p.ByHour.ShouldBeTrue();
    }

    [Fact]
    public void Late_evening_UTC_is_already_the_next_day_in_Manila()
    {
        var p = PortalPeriod.For(PortalPeriodKind.Today, new DateTimeOffset(2026, 12, 22, 17, 0, 0, TimeSpan.Zero), Manila);
        p.From.ShouldBe(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Week_starts_on_Monday_and_month_on_the_first()
    {
        var now = new DateTimeOffset(2026, 12, 24, 2, 0, 0, TimeSpan.Zero); // Thursday in Manila
        var week = PortalPeriod.For(PortalPeriodKind.ThisWeek, now, Manila);
        week.From.ShouldBe(new DateTimeOffset(2026, 12, 20, 16, 0, 0, TimeSpan.Zero)); // Monday Dec 21 00:00 Manila
        week.ByHour.ShouldBeFalse();
        var month = PortalPeriod.For(PortalPeriodKind.ThisMonth, now, Manila);
        month.From.ShouldBe(new DateTimeOffset(2026, 11, 30, 16, 0, 0, TimeSpan.Zero));
        month.To.ShouldBe(new DateTimeOffset(2026, 12, 24, 16, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Buckets_cover_every_hour_and_sum_sales()
    {
        var now = new DateTimeOffset(2026, 12, 22, 4, 0, 0, TimeSpan.Zero);
        var p = PortalPeriod.For(PortalPeriodKind.Today, now, Manila);
        var sales = new List<(DateTimeOffset, decimal)> { (p.From.AddHours(9).AddMinutes(5), 100m), (p.From.AddHours(9).AddMinutes(50), 25m) };
        var buckets = PortalDashboardHandler.Buckets(sales, p, Manila, now);
        buckets.Count.ShouldBe(24);
        buckets[9].NetSales.ShouldBe(125m);
        buckets[9].SalesCount.ShouldBe(2);
        buckets.Sum(b => b.NetSales).ShouldBe(125m);
    }

    [Fact]
    public void Today_is_compared_with_yesterday_until_the_same_time()
    {
        var now = new DateTimeOffset(2026, 12, 22, 4, 0, 0, TimeSpan.Zero); // noon in Manila
        var today = PortalPeriod.For(PortalPeriodKind.Today, now, Manila);
        var yesterday = today.Before(Manila);
        yesterday.To.ShouldBe(today.From);
        var sales = new List<(DateTimeOffset, decimal)> { (yesterday.From.AddHours(9), 100m), (yesterday.From.AddHours(15), 900m) };

        var before = PortalDashboardHandler.Compare(sales, yesterday, today, Manila, now);
        before.NetSales.ShouldBe(100m); // the 3 PM sale is still to come today
        before.SalesCount.ShouldBe(1);
        before.Chart.Sum(b => b.NetSales).ShouldBe(1000m); // the chart shows the whole day
        PortalComparison.Change(150m, before.NetSales).ShouldBe(0.5m);
        PortalComparison.Change(150m, 0m).ShouldBeNull();
    }

    [Fact]
    public void A_finished_day_is_compared_with_the_whole_day_before()
    {
        var now = new DateTimeOffset(2026, 12, 22, 4, 0, 0, TimeSpan.Zero);
        var yesterday = PortalPeriod.For(PortalPeriodKind.Yesterday, now, Manila);
        var before = yesterday.Before(Manila);
        PortalDashboardHandler.Compare([(before.From.AddHours(20), 70m)], before, yesterday, Manila, now).NetSales.ShouldBe(70m);
    }

    [Fact]
    public void The_period_before_is_a_whole_week_or_calendar_month()
    {
        var now = new DateTimeOffset(2026, 12, 31, 2, 0, 0, TimeSpan.Zero);
        var week = PortalPeriod.For(PortalPeriodKind.ThisWeek, now, Manila);
        (week.From - week.Before(Manila).From).ShouldBe(TimeSpan.FromDays(7));
        var month = PortalPeriod.For(PortalPeriodKind.ThisMonth, now, Manila);
        var november = month.Before(Manila);
        PortalDashboardHandler.Buckets([], november, Manila, now).Count.ShouldBe(30);
        // Dec 31 has no day in November to match: the total stops at the end of November and December 1 is not counted.
        PortalDashboardHandler.Compare([(november.To, 5m), (november.To.AddMinutes(-1), 7m)], november, month, Manila, now).NetSales.ShouldBe(7m);
    }

    [Fact]
    public void Last_month_is_the_whole_calendar_month_also_over_new_year()
    {
        var now = new DateTimeOffset(2027, 1, 5, 2, 0, 0, TimeSpan.Zero);
        var last = PortalPeriod.For(PortalPeriodKind.LastMonth, now, Manila);
        (last.From, last.To, last.ByHour).ShouldBe((PortalPeriod.ToUtc(new DateOnly(2026, 12, 1), Manila), PortalPeriod.ToUtc(new DateOnly(2027, 1, 1), Manila), false));
        var before = last.Before(Manila);
        (before.From, before.To).ShouldBe((PortalPeriod.ToUtc(new DateOnly(2026, 11, 1), Manila), last.From));
        PortalDashboardHandler.SameTime(before, last, now).ShouldBe(before.To);
        PortalPeriod.Parse(PortalPeriod.Key(PortalPeriodKind.LastMonth)).ShouldBe(PortalPeriodKind.LastMonth);
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/sales?period=week", "/sales?period=week")]
    [InlineData("https://evil.example/", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData(null, "/")]
    public void Return_address_after_sign_in_stays_on_the_portal(string? input, string expected) =>
        UniversalPOS.Admin.Components.Pages.Account.Login.Safe(input).ShouldBe(expected);
}
