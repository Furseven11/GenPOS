using System.Globalization;

namespace UniversalPOS.Admin.Portal;

/// <summary>Owner-facing formats (DESIGN.md): ₱12,345.00 and "Dec 22, 2026 · 7:12 PM" in the store's time zone.</summary>
public static class Fmt
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Peso(decimal value) => (value < 0 ? "-₱" : "₱") + Math.Abs(value).ToString("N2", Inv);

    /// <summary>Chart axis labels: ₱750, ₱3.8k, ₱1.2M.</summary>
    public static string PesoShort(decimal value) => value >= 1_000_000 ? "₱" + (value / 1_000_000).ToString("0.#", Inv) + "M"
        : value >= 1000 ? "₱" + (value / 1000).ToString("0.#", Inv) + "k"
        : "₱" + value.ToString("0", Inv);

    public static string Count(int value) => value.ToString("N0", Inv);

    /// <summary>Download sizes: "62 MB" (never 0).</summary>
    public static string FileSize(long bytes) => Math.Max(1, Math.Round(bytes / 1_000_000m)).ToString("N0", Inv) + " MB";

    public static string When(DateTimeOffset? utc, TimeZoneInfo zone) => utc is { } v
        ? TimeZoneInfo.ConvertTime(v, zone).ToString("MMM d, yyyy · h:mm tt", Inv)
        : "Never";

    public static string Day(DateOnly day) => day.ToString("MMM d, yyyy", Inv);

    public static string Time(DateTimeOffset utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(utc, zone).ToString("h:mm tt", Inv);
}
