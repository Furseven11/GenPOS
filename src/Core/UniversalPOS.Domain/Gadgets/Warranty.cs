using System.Globalization;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Gadgets;

/// <summary>Who handles a warranty claim after the replacement days.</summary>
public enum WarrantyBy
{
    Store = 1,
    ServiceCenter = 2,
    Supplier = 3,
}

/// <summary>
/// Warranty of a product or category (docs/SPRINT-14.md §2): the unit is swapped within <see cref="ReplaceDays"/>, then
/// repaired until <see cref="Months"/> are over. A product without its own terms takes its category's.
/// </summary>
public sealed record WarrantyTerms
{
    public const int MaxReplaceDays = 366;
    public const int MaxMonths = 120;

    public WarrantyTerms(int replaceDays, int months, WarrantyBy by)
    {
        if (replaceDays is < 0 or > MaxReplaceDays)
        {
            throw new DomainException($"Replacement days are 0 to {MaxReplaceDays}.");
        }

        if (months is < 0 or > MaxMonths)
        {
            throw new DomainException($"Warranty months are 0 to {MaxMonths}.");
        }

        if (!Enum.IsDefined(by))
        {
            throw new DomainException("Choose who handles the warranty.");
        }

        ReplaceDays = replaceDays;
        Months = months;
        By = by;
    }

    public int ReplaceDays { get; }

    public int Months { get; }

    public WarrantyBy By { get; }

    public bool IsNone => ReplaceDays == 0 && Months == 0;

    public static WarrantyTerms? From(int? replaceDays, int? months, WarrantyBy? by) =>
        replaceDays is null && months is null ? null : new WarrantyTerms(replaceDays ?? 0, months ?? 0, by ?? WarrantyBy.Store);

    /// <summary>The terms counted from the day of sale.</summary>
    public WarrantyDates? On(DateOnly sold) => IsNone ? null
        : new WarrantyDates(ReplaceDays == 0 ? null : sold.AddDays(ReplaceDays), Months == 0 ? null : sold.AddMonths(Months), By);

    public static string Name(WarrantyBy by) => by switch
    {
        WarrantyBy.ServiceCenter => "Service center",
        WarrantyBy.Supplier => "Supplier",
        _ => "This branch",
    };
}

/// <summary>The warranty of one sold unit, as it was on the day of sale. A swapped unit keeps these dates.</summary>
/// <param name="ReplaceUntil">Last day the unit can be swapped.</param>
/// <param name="Until">Last day of the service warranty.</param>
public sealed record WarrantyDates(DateOnly? ReplaceUntil, DateOnly? Until, WarrantyBy By)
{
    public DateOnly? Last => Until is { } u && (ReplaceUntil is not { } r || u >= r) ? u : ReplaceUntil;

    /// <summary>"30 days replacement, then service until Dec 23, 2027" as printed under the item.</summary>
    public string Text(DateOnly sold)
    {
        var days = ReplaceUntil is { } r ? r.DayNumber - sold.DayNumber : 0;
        var replace = days > 0 ? $"{days} {(days == 1 ? "day" : "days")} replacement" : null;
        var service = Until is { } until ? $"{Service} until {Day(until)}" : null;
        return replace is null ? Capital(service ?? "none") : service is null ? replace : $"{replace}, then {service}";
    }

    /// <summary>What the warranty still gives on <paramref name="today"/>.</summary>
    public string StateOn(DateOnly today) =>
        ReplaceUntil is { } r && today <= r ? $"Replacement until {Day(r)}"
        : Until is { } u && today <= u ? $"{Capital(Service)} until {Day(u)}"
        : Last is { } last ? $"Ended {Day(last)}" : "No warranty";

    public bool CoversOn(DateOnly today) => Last is { } last && today <= last;

    private string Service => By switch
    {
        WarrantyBy.ServiceCenter => "service center",
        WarrantyBy.Supplier => "service by supplier",
        _ => "service",
    };

    public static string Day(DateOnly d) => d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
