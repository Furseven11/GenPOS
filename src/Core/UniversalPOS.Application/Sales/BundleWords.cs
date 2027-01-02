using System.Globalization;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>Bundle prices in words (docs/SPRINT-50.md), the same on every screen.</summary>
public static class BundleWords
{
    /// <summary>How a line was made: "25 KG for ₱1,020.00 + 1 KG × ₱44.00".</summary>
    public static string Of(IReadOnlyList<PricePart> parts, string unit)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return string.Join(" + ", parts.Select(p => p.BundleSize is { } size && p.BundleTotal is { } total
            ? Sold(p.Quantity.Value, size.Value, unit, total.Amount)
            : $"{Number(p.Quantity.Value)} {unit} × ₱{Peso(p.UnitPrice.Amount)}"));
    }

    /// <summary>"25 KG for ₱1,020.00", or "2 × 50 KG at ₱2,030.00" for more than one bundle.</summary>
    public static string Sold(decimal quantity, decimal size, string unit, decimal total)
    {
        var sets = quantity / size;
        return sets == 1 ? $"{Number(size)} {unit} for ₱{Peso(total)}" : $"{Number(sets)} × {Number(size)} {unit} at ₱{Peso(total)}";
    }

    internal static string Number(decimal value) => value.ToString("#,##0.###", CultureInfo.InvariantCulture);

    private static string Peso(decimal value) => value.ToString("#,##0.00", CultureInfo.InvariantCulture);
}
