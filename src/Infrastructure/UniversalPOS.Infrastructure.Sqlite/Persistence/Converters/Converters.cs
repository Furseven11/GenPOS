using System.Globalization;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Converters;

/// <summary>Money ↔ INTEGER scaled ×10,000 so SQLite can compare, order and sum exactly.</summary>
public sealed class MoneyToScaledLongConverter() : ValueConverter<Money, long>(m => m.ToScaled(), v => Money.FromScaled(v));

public sealed class QuantityToScaledLongConverter() : ValueConverter<Quantity, long>(q => q.ToScaled(), v => Quantity.FromScaled(v));

/// <summary>
/// DateTimeOffset ↔ fixed-width UTC ISO-8601 TEXT (<c>2026-12-12T01:02:03.0000000Z</c>).
/// Fixed width + always UTC means text order equals time order, so SQLite can ORDER BY / compare.
/// </summary>
public sealed class UtcDateTimeOffsetToStringConverter() : ValueConverter<DateTimeOffset, string>(
    v => ToText(v),
    s => FromText(s))
{
    public const string Format = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    public static string ToText(DateTimeOffset value) =>
        value.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture);

    public static DateTimeOffset FromText(string text) =>
        new(DateTime.SpecifyKind(DateTime.ParseExact(text, Format, CultureInfo.InvariantCulture), DateTimeKind.Utc));
}

/// <summary>A rate or other plain decimal ↔ INTEGER scaled ×10,000 (4 decimal places), exact and sortable.</summary>
public sealed class DecimalToScaledLongConverter() : ValueConverter<decimal, long>(d => (long)(d * 10_000m), v => v / 10_000m);
