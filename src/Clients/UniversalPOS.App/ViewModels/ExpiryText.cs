using System.Globalization;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Inventory;

namespace UniversalPOS.App.ViewModels;

/// <summary>One expiration date on a screen. The badge says it in words; the colour only helps.</summary>
public sealed record ExpiringRow(ExpiryRow Row, string Title, string Detail, string Badge, bool IsExpired, bool IsSoon, bool CanChange)
{
    public Guid Id => Row.Id;

    public bool IsGood => !IsExpired && !IsSoon;
}

/// <summary>Words and questions about expiration dates, the same on every screen (docs/SPRINT-51.md).</summary>
public static class ExpiryText
{
    public const string Format = "yyyy-MM-dd";

    public static string Date(DateOnly date) => date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);

    /// <summary>The text of a DateField; blank = no date.</summary>
    public static DateOnly? Read(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public static string Badge(ExpiryRow row) => row.DaysLeft switch
    {
        < 0 => "Expired",
        0 => "Last day today",
        1 => "1 day left",
        var days => $"{days} days left",
    };

    /// <summary>In the list of everything that expires soon: the item first.</summary>
    public static ExpiringRow InList(ExpiryRow row, bool canChange) =>
        new(row, row.Name, $"{Numbers.Quantity(row.Left)} {row.UnitCode} · {Date(row.ExpiresOn)}", Badge(row), row.IsExpired, !row.IsExpired, canChange);

    /// <summary>On the page of one item: how many first.</summary>
    public static ExpiringRow OfItem(ExpiryRow row, int warnDays, bool canChange) =>
        new(row, $"{Numbers.Quantity(row.Left)} {row.UnitCode}", Date(row.ExpiresOn), row.DaysLeft > warnDays ? "Good" : Badge(row), row.IsExpired,
            !row.IsExpired && row.DaysLeft <= warnDays, canChange);

    /// <summary>Asks how many were found; null when cancelled.</summary>
    public static async Task<(decimal Found, string? Error)?> AskFoundAsync(INavigator navigator, ExpiryRow row)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        ArgumentNullException.ThrowIfNull(row);
        var text = await navigator.PromptAsync($"Take out {row.Name}",
            $"{(row.IsExpired ? "Expired" : "Expires")} {Date(row.ExpiresOn)}. Up to {Numbers.Quantity(row.Left)} {row.UnitCode} may still be on the shelf. "
            + "How many did you find? Type 0 when none are left.", "Take out", 12);
        return text is null ? null
            : Numbers.TryParse(text, out var found) && found >= 0 ? (found, null)
            : (0, $"Type how many {row.UnitCode} you found, or 0 when none are left.");
    }

    public static string TakenOut(ExpiryRow row, decimal found) => found == 0
        ? "None left. The date is off the list; the stock did not change."
        : $"{Numbers.Quantity(found)} {row.UnitCode} taken out of stock.";
}
