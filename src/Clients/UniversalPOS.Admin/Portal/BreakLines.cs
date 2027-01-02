using System.Globalization;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Admin.Portal;

/// <summary>One line of the quantity prices table as it stands in the boxes.</summary>
public sealed record BreakLine(string? Unit, string? From, string? Price, bool Bundle = false);

/// <summary>The quantity prices table of a product form (QuantityPriceLines.razor): boxes break.unit.0, break.from.0, break.price.0, break.kind.0 and so on.</summary>
internal static class BreakLines
{
    /// <summary>What the form was opened with, in one hidden box.</summary>
    public const string ShownName = "break.shown";

    /// <summary>The kind of a line that is a bundle (docs/SPRINT-50.md); anything else is "this many or more".</summary>
    public const string Bundle = "bundle";

    private const int MostUnits = 20;

    public static int Most(int units) => PriceBreaks.MaxPerUnit * Math.Clamp(units, 1, MostUnits);

    public static IReadOnlyList<BreakLine> Of(IEnumerable<PortalBreak> breaks) =>
        breaks.Select(b => new BreakLine(b.UnitId.ToString(), FormNumbers.Text(b.From), b.Price.ToString("#,0.00##", CultureInfo.InvariantCulture), b.Bundle)).ToList();

    /// <summary>The lines as they were typed, to show them again after an error.</summary>
    public static IReadOnlyList<BreakLine> Typed(IFormCollection form) =>
        Enumerable.Range(0, Most(MostUnits)).Where(i => form.ContainsKey($"break.from.{i}"))
            .Select(i => new BreakLine(form[$"break.unit.{i}"], form[$"break.from.{i}"], form[$"break.price.{i}"], form[$"break.kind.{i}"] == Bundle))
            .Where(l => !string.IsNullOrWhiteSpace(l.From) || !string.IsNullOrWhiteSpace(l.Price)).ToList();

    /// <summary>The filled lines; one without a unit is for the unit the product is counted in.</summary>
    /// <exception cref="PortalCatalogException">A line is half filled, or holds something that is not a number.</exception>
    public static IReadOnlyList<PortalBreak> Read(IFormCollection form, Guid baseUnit) => Typed(form).Select((l, i) => PortalCatalogException.For(i, () =>
    {
        var (from, price) = (FormNumbers.Read(l.From, "the quantity"), FormNumbers.Read(l.Price, "the price"));
        return from is null || price is null
            ? throw new PortalCatalogException("Type both the quantity and the price of a quantity price, or empty both to remove it.")
            : new PortalBreak(Guid.TryParse(l.Unit, out var unit) ? unit : baseUnit, from.Value, price.Value, l.Bundle);
    })).ToList();

    /// <summary>The line that an error is about, or null when it is about something else.</summary>
    public static int? Wrong(PortalCatalogException error, IReadOnlyList<PortalBreak>? read) =>
        error.Line as int? ?? (error.Line is PortalBreak && read is not null ? Enumerable.Range(0, read.Count).Where(i => ReferenceEquals(read[i], error.Line)).Select(i => (int?)i).FirstOrDefault() : null);

    public static string Shown(IEnumerable<PortalBreak> breaks) =>
        string.Join(';', breaks.Select(b => string.Create(CultureInfo.InvariantCulture, $"{b.UnitId}|{b.From}|{b.Price}{(b.Bundle ? "|" + Bundle : string.Empty)}")));

    public static IReadOnlyList<PortalBreak> ReadShown(IFormCollection form) =>
        form[ShownName].ToString().Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('|')).Where(x => x.Length is 3 or 4)
            .Select(x => Guid.TryParse(x[0], out var unit) && decimal.TryParse(x[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var from)
                                                           && decimal.TryParse(x[2], NumberStyles.Number, CultureInfo.InvariantCulture, out var price)
                ? new PortalBreak(unit, from, price, x.Length == 4) : null)
            .OfType<PortalBreak>().ToList();
}
