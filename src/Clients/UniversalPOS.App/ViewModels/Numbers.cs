using System.Globalization;

namespace UniversalPOS.App.ViewModels;

/// <summary>Reads and shows amounts the way the user types them (device culture first, then "1234.50").</summary>
public static class Numbers
{
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var t = text.Trim().Replace("₱", string.Empty, StringComparison.Ordinal).Trim();
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.CurrentCulture, out value)
               || decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    public static string Money(decimal? amount) => amount is { } a ? "₱" + a.ToString("#,##0.00", CultureInfo.CurrentCulture) : "no price";

    public static string Quantity(decimal value) => value.ToString("0.###", CultureInfo.CurrentCulture);
}
