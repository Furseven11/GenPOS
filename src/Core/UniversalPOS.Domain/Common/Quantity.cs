using System.Globalization;

namespace UniversalPOS.Domain.Common;

/// <summary>
/// Quantity (pieces, kg, litres...) with exactly 4 decimal places. May be negative for stock deltas.
/// Stored like <see cref="Money"/>: numeric(19,4) / scaled long.
/// </summary>
public readonly record struct Quantity : IComparable<Quantity>
{
    public const int Scale = 4;

    public Quantity(decimal value)
    {
        var rounded = decimal.Round(value, Scale, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded) > Money.MaxAbsolute)
        {
            throw new DomainException("Quantity is out of range.");
        }

        Value = rounded;
    }

    public decimal Value { get; }

    public static Quantity Zero => default;

    public static Quantity One => new(1m);

    public static Quantity FromScaled(long scaled) => new(scaled / 10_000m);

    public long ToScaled() => (long)(Value * 10_000m);

    public static Quantity operator +(Quantity a, Quantity b) => new(a.Value + b.Value);

    public static Quantity operator -(Quantity a, Quantity b) => new(a.Value - b.Value);

    public static Quantity operator -(Quantity a) => new(-a.Value);

    public static bool operator <(Quantity a, Quantity b) => a.Value < b.Value;

    public static bool operator >(Quantity a, Quantity b) => a.Value > b.Value;

    public static bool operator <=(Quantity a, Quantity b) => a.Value <= b.Value;

    public static bool operator >=(Quantity a, Quantity b) => a.Value >= b.Value;

    public static Quantity Add(Quantity a, Quantity b) => a + b;

    public static Quantity Subtract(Quantity a, Quantity b) => a - b;

    public static Quantity Negate(Quantity a) => -a;

    public int CompareTo(Quantity other) => Value.CompareTo(other.Value);

    public override string ToString() => Value.ToString("0.####", CultureInfo.InvariantCulture);
}
