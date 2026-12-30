using System.Text.Json;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Catalog;

/// <summary>Reads a product record as <see cref="CatalogPayloads.Product"/> wrote it: on the devices after a download, on the portal before a change.</summary>
internal static class ProductPayload
{
    /// <returns>null when the record doesn't say its type, base unit or tax category.</returns>
    public static RemoteProduct? Read(JsonElement p)
    {
        if (!Enum.TryParse<ProductType>(Text(p, "type"), out var type) || Id(p, "baseUnitId") is not { } baseUnit
            || Id(p, "taxCategoryId") is not { } taxCategory)
        {
            return null;
        }

        var packs = Items(p, "units").Where(u => Id(u, "unitId") is not null)
            .Select(u => (Id(u, "unitId")!.Value, new Quantity(Number(u, "quantityInBase") ?? 0m))).ToList();
        var codes = Items(p, "barcodes").Where(b => Text(b, "code") is not null && Id(b, "unitId") is not null)
            .Select(b => (Text(b, "code")!, Id(b, "unitId")!.Value)).ToList();
        return new RemoteProduct(Text(p, "sku") ?? string.Empty, Text(p, "name") ?? "?", Text(p, "receiptName"), type, baseUnit, taxCategory,
            Id(p, "categoryId"), Id(p, "brandId"), Bool(p, "allowPriceOverride") ?? false, Bool(p, "scPwdQualified") ?? false, Bool(p, "bnpc") ?? false,
            Bool(p, "returnable") ?? true, Bool(p, "isActive") ?? true, packs, codes,
            Enum.TryParse<SerialTracking>(Text(p, "serialTracking"), out var serials) ? new RemoteGadget(serials, Text(p, "specs"), Warranty(p)) : null,
            Enum.TryParse<BusinessArea>(Text(p, "areas"), out var areas) ? areas : null,
            SoldAt(p));
    }

    /// <summary>null when the record doesn't say; empty = every branch.</summary>
    public static IReadOnlyList<Guid>? SoldAt(JsonElement p) => p.TryGetProperty("soldAt", out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.String).Select(b => b.TryGetGuid(out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList()
        : null;

    private static WarrantyTerms? Warranty(JsonElement p) => WarrantyTerms.From((int?)Number(p, "warrantyReplaceDays"), (int?)Number(p, "warrantyMonths"),
        Enum.TryParse<WarrantyBy>(Text(p, "warrantyBy"), out var by) ? by : null);

    private static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Guid? Id(JsonElement root, string name) =>
        Text(root, name) is { } t && Guid.TryParse(t, out var g) && g != Guid.Empty ? g : null;

    private static bool? Bool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static decimal? Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
}
