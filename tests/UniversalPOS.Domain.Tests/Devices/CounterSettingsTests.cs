using Shouldly;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Tests.Devices;

/// <summary>Settings of a counter that the owner can change on the portal (docs/SPRINT-40.md).</summary>
public sealed class CounterSettingsTests
{
    private static readonly CounterSettings Start = new(
        new CounterPrinter(CounterPrinterConnection.Bluetooth, null, 9100, "POS-58", 58, false), new CounterSignIn(SignInStyle.UserTiles, 5, 5, 6, 60, 1500),
        new CounterCash(true, true, true, 1000m, 50m), new CounterSelling(10m, "Thank you!"), new CounterFood(OrderType.DineIn, true, false),
        new CounterFastFood(10, false), new CounterGadgets(7, 7, "Ask first.", true));

    [Fact]
    public void Takes_what_the_portal_changed_and_keeps_what_only_the_counter_changed()
    {
        var mine = Start with { Cash = Start.Cash! with { BlindCount = false } };
        var portal = Start with { SignIn = Start.SignIn! with { AutoLockMinutes = 15 } };

        var after = mine.Take(portal, Start);

        after.SignIn!.AutoLockMinutes.ShouldBe(15);
        after.Cash!.BlindCount.ShouldBeFalse();
        (after with { SignIn = Start.SignIn, Cash = Start.Cash }).ShouldBe(Start);
    }

    [Fact]
    public void The_portal_wins_when_both_changed_the_same_part_and_a_part_that_is_not_sent_stays()
    {
        var mine = Start with { Selling = new CounterSelling(20m, null) };

        mine.Take(Start with { Selling = new CounterSelling(5m, "Bye") }, Start).Selling.ShouldBe(new CounterSelling(5m, "Bye"));
        mine.Take(new CounterSettings(null, null, null, null, null, null, null), Start).ShouldBe(mine);
        Start.Take(mine, null).ShouldBe(mine);
    }

    [Fact]
    public void Goes_over_the_full_settings_without_touching_what_the_portal_does_not_show()
    {
        var security = new SecuritySettings(5, 5, 6, 60, 48, SignInStyle.UserTiles);
        (Start.SignIn! with { AutoLockMinutes = 12 }).On(security).ShouldSatisfyAllConditions(s => s.AutoLockMinutes.ShouldBe(12), s => s.RevokedGraceHours.ShouldBe(48));

        var sales = SalesSettings.Default with { PaymentMethods = [SalesSettings.Default.PaymentMethods[0]] };
        new CounterSelling(0m, null).On(sales).ShouldSatisfyAllConditions(s => s.PaymentMethods.Count.ShouldBe(1), s => s.DiscountLimitPercent.ShouldBe(0m), s => s.ReceiptFooter.ShouldBeNull());
        Start.Cash!.On(CashSettings.Default).DefaultStartingFund.ShouldBe(1000m);
    }

    [Theory]
    [InlineData("192.168.1.50", 9100, 80, true)]
    [InlineData("printer.local", 9100, 58, true)]
    [InlineData("", 9100, 80, false)]
    [InlineData("two words", 9100, 80, false)]
    [InlineData("192.168.1.50", 0, 80, false)]
    [InlineData("192.168.1.50", 9100, 76, false)]
    public void Checks_a_network_printer(string host, int port, int paper, bool right)
    {
        var printer = new CounterPrinter(CounterPrinterConnection.Network, host, port, null, paper, false);
        if (right)
        {
            printer.Validate();
        }
        else
        {
            Should.Throw<DomainException>(printer.Validate);
        }
    }

    [Fact]
    public void Refuses_values_the_counter_itself_would_refuse()
    {
        CounterSettings[] wrong =
        [
            Start with { SignIn = Start.SignIn! with { AutoLockMinutes = 0 } },
            Start with { SignIn = Start.SignIn! with { AutoSignInMilliseconds = 1234 } },
            Start with { Cash = Start.Cash! with { StartingFund = -1m } },
            Start with { Cash = Start.Cash! with { VarianceThreshold = 5_000_000m } },
            Start with { Selling = new CounterSelling(101m, null) },
            Start with { Selling = new CounterSelling(10m, new string('x', 201)) },
            Start with { FastFood = new CounterFastFood(0, false) },
            Start with { Gadgets = Start.Gadgets! with { QuotationDays = 0 } },
            Start with { Gadgets = Start.Gadgets! with { DepositRule = " " } },
        ];
        Start.Validate();
        foreach (var settings in wrong)
        {
            Should.Throw<DomainException>(settings.Validate);
        }
    }
}
