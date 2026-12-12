using System.Globalization;

namespace UniversalPOS.Domain.Common;

/// <summary>
/// Monetary amount in the business currency, stored with exactly 4 decimal places
/// (numeric(19,4) on PostgreSQL, scaled long ×10,000 on SQLite). Never use float/double for money.
/// Rounding is half away from zero, the usual commercial rounding.
/// </summary>
public readonly record struct Money : IComparable<Money>
{
    public const int Scale = 4;

    /// <summary>Largest absolute value that fits numeric(19,4) and a scaled Int64.</summary>
    public const decimal MaxAbsolute = 922_337_203_685_477.5807m;

    public Money(decimal amount)
    {
        var rounded = decimal.Round(amount, Scale, MidpointRounding.AwayFromZero);
        if (Math.Abs(rounded) > MaxAbsolute)
        {
            throw new DomainException("Amount is out of range.");
        }

        Amount = rounded;
    }

    public decimal Amount { get; }

    public static Money Zero => default;

    public static Money FromScaled(long scaled) => new(scaled / 10_000m);

    public long ToScaled() => (long)(Amount * 10_000m);

    /// <summary>Rounded to centavos (2 dp) for display and printed totals.</summary>
    public decimal ToCentavos() => decimal.Round(Amount, 2, MidpointRounding.AwayFromZero);

    public bool IsNegative => Amount < 0;

    public static Money operator +(Money a, Money b) => new(a.Amount + b.Amount);

    public static Money operator -(Money a, Money b) => new(a.Amount - b.Amount);

    public static Money operator -(Money a) => new(-a.Amount);

    public static Money operator *(Money a, decimal factor) => new(a.Amount * factor);

    public static Money operator *(Money a, Quantity q) => new(a.Amount * q.Value);

    public static bool operator <(Money a, Money b) => a.Amount < b.Amount;

    public static bool operator >(Money a, Money b) => a.Amount > b.Amount;

    public static bool operator <=(Money a, Money b) => a.Amount <= b.Amount;

    public static bool operator >=(Money a, Money b) => a.Amount >= b.Amount;

    public static Money Add(Money a, Money b) => a + b;

    public static Money Subtract(Money a, Money b) => a - b;

    public static Money Negate(Money a) => -a;

    public static Money Multiply(Money a, decimal factor) => a * factor;

    public int CompareTo(Money other) => Amount.CompareTo(other.Amount);

    public override string ToString() => Amount.ToString("0.0000", CultureInfo.InvariantCulture);
}
