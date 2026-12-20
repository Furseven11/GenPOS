using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Cash;

/// <summary>Drawer and shift settings (business_settings key "cash").</summary>
/// <param name="ShiftRequired">The till sells only while a shift is open on the terminal.</param>
/// <param name="SharedDrawer">Every cashier sells into the terminal's one open shift; otherwise only the cashier who opened it.</param>
/// <param name="BlindCount">The cashier enters the count before seeing the expected cash.</param>
/// <param name="Denominations">Bills and coins offered on the count screen, largest first.</param>
/// <param name="VarianceThreshold">Over/short above this needs a manager (any over/short needs a reason).</param>
/// <param name="DefaultStartingFund">Suggested change fund when opening a shift.</param>
public sealed record CashSettings(
    bool ShiftRequired,
    bool SharedDrawer,
    bool BlindCount,
    IReadOnlyList<decimal> Denominations,
    decimal VarianceThreshold,
    decimal DefaultStartingFund)
{
    public static CashSettings Default { get; } = new(true, true, true,
        [1000m, 500m, 200m, 100m, 50m, 20m, 10m, 5m, 1m, 0.25m], 100m, 1000m);

    public void Validate()
    {
        if (Denominations.Count == 0 || Denominations.Any(d => d <= 0 || d != decimal.Round(d, 2)))
        {
            throw new DomainException("Denominations must be peso amounts above zero.");
        }

        if (Denominations.Distinct().Count() != Denominations.Count)
        {
            throw new DomainException("Each denomination may appear once.");
        }

        if (VarianceThreshold < 0 || DefaultStartingFund < 0)
        {
            throw new DomainException("The over/short limit and the starting fund can't be negative.");
        }
    }
}
