using UniversalPOS.Domain.Common;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Converters;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

public class ConverterTests
{
    [Fact]
    public void Money_and_quantity_round_trip_through_scaled_long()
    {
        var money = new MoneyToScaledLongConverter();
        var m = new Money(1234.5678m);
        ((long)money.ConvertToProvider(m)!).ShouldBe(12345678L);
        money.ConvertFromProvider(12345678L).ShouldBe(m);

        var qty = new QuantityToScaledLongConverter();
        qty.ConvertFromProvider(qty.ConvertToProvider(new Quantity(-0.5m))).ShouldBe(new Quantity(-0.5m));
    }

    [Fact]
    public void Utc_text_preserves_instant_and_sorts_chronologically()
    {
        var a = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(1);
        var b = new DateTimeOffset(2026, 1, 2, 11, 4, 5, TimeSpan.FromHours(8)).AddTicks(2); // same hour, later tick

        var ta = UtcDateTimeOffsetToStringConverter.ToText(a);
        var tb = UtcDateTimeOffsetToStringConverter.ToText(b);

        ta.ShouldEndWith("Z");
        string.CompareOrdinal(ta, tb).ShouldBeLessThan(0);
        UtcDateTimeOffsetToStringConverter.FromText(tb).ShouldBe(b);
        UtcDateTimeOffsetToStringConverter.FromText(tb).Offset.ShouldBe(TimeSpan.Zero);
    }
}
