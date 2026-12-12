using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Tests;

public class QuantityTests
{
    [Fact]
    public void Rounds_to_four_decimals_and_allows_negative_deltas()
    {
        new Quantity(0.12345m).Value.ShouldBe(0.1235m);
        (Quantity.Zero - Quantity.One).Value.ShouldBe(-1m);
    }

    [Fact]
    public void Scaled_long_round_trips()
    {
        var q = new Quantity(2.5005m);
        Quantity.FromScaled(q.ToScaled()).ShouldBe(q);
        q.ToScaled().ShouldBe(25005L);
    }
}
