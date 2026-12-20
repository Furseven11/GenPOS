using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Tests;

public class MoneyTests
{
    [Theory]
    [InlineData("1.23455", "1.2346")]
    [InlineData("1.23445", "1.2345")]
    [InlineData("-1.23455", "-1.2346")]
    [InlineData("0.00005", "0.0001")]
    [InlineData("10", "10.0000")]
    public void Rounds_to_four_decimals_half_away_from_zero(string input, string expected)
    {
        var money = new Money(decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture));
        money.ToString().ShouldBe(expected);
    }

    [Fact]
    public void Arithmetic_keeps_four_decimals()
    {
        var price = new Money(19.99m);
        var total = price * new Quantity(3m);
        total.Amount.ShouldBe(59.97m);
        (total - price).Amount.ShouldBe(39.98m);
        (new Money(10m) * (1m / 3m)).Amount.ShouldBe(3.3333m);
    }

    [Fact]
    public void Centavo_rounding_for_display()
    {
        new Money(12.345m).ToCentavos().ShouldBe(12.35m);
        new Money(12.3449m).ToCentavos().ShouldBe(12.34m);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1234.5678")]
    [InlineData("-0.0001")]
    [InlineData("922337203685477.5807")]
    [InlineData("-922337203685477.5807")]
    public void Scaled_long_round_trips(string input)
    {
        var money = new Money(decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture));
        Money.FromScaled(money.ToScaled()).ShouldBe(money);
    }

    [Fact]
    public void Out_of_range_is_rejected()
    {
        Should.Throw<DomainException>(() => new Money(Money.MaxAbsolute + 1m));
    }

    [Fact]
    public void Value_equality()
    {
        new Money(1.5m).ShouldBe(new Money(1.50000m));
        (new Money(1m) < new Money(2m)).ShouldBeTrue();
    }
}
