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
