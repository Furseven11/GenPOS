using System.Globalization;
using UniversalPOS.Application.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>Reads numbers the way people type them in the portal's forms: "1,250.50", "₱65".</summary>
internal static class FormNumbers
{
    /// <returns>null when the box is empty.</returns>
    /// <exception cref="PortalCatalogException">Something was typed that is not a number.</exception>
    public static decimal? Read(string? typed, string what, int decimals = 4)
    {
        var text = (typed ?? string.Empty).Replace(",", string.Empty, StringComparison.Ordinal).Replace("₱", string.Empty, StringComparison.Ordinal).Trim();
        return text.Length == 0 ? null
            : decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && Math.Abs(value) < 1_000_000_000m
                ? Math.Round(value, decimals)
                : throw new PortalCatalogException($"\"{typed}\" is not a number. Type {what} like 65.50.");
    }

    public static decimal? Money(string? typed, string what) => Read(typed, what, 2);

    /// <summary>A date box sends "2027-01-31"; null when it is empty.</summary>
    public static DateOnly? Date(string? typed, string what) => string.IsNullOrWhiteSpace(typed) ? null
        : DateOnly.TryParseExact(typed.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date
        : throw new PortalCatalogException($"Choose {what} from the calendar, or type it like 2027-01-31.");

    /// <summary>12 or 12.5, never 12.5000.</summary>
    public static string Text(decimal value) => value.ToString("#,0.####", CultureInfo.InvariantCulture);
}
