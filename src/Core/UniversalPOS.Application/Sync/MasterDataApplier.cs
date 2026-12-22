using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Application.Sync;

/// <summary>
/// Device side of the download (Sprint 10 Step 3): applies one server record to the local catalog. Server wins: a record
/// is taken when this device has no copy or an older version; the same or a newer local version is left alone (a newer
/// one is on its way up). Never writes outbox rows, so nothing pulled is uploaded again. Returns null when done, or why
/// the record has to wait (it is kept and tried again on the next download); a returned reason never leaves anything
/// half-changed. A broken rule throws <see cref="DomainException"/> and the caller rolls the transaction back.
/// </summary>
public sealed class MasterDataApplier(
    IUnitRepository units,
    ICategoryRepository categories,
    IBrandRepository brands,
    ITaxRepository taxes,
    IPriceListRepository priceLists,
    IPriceRepository prices,
    IProductRepository products)
{
    public async Task<string?> ApplyAsync(Guid tenantId, SyncChangeDto change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        var p = change.Payload;
        if (p.ValueKind != JsonValueKind.Object || (Id(p, "tenantId") is { } t && t != tenantId))
        {
            return "The record is not for this business.";
        }

        var at = Time(p, "updatedAt") ?? Time(p, "createdAt") ?? DateTimeOffset.UtcNow;
        return change.Kind switch
        {
            "unit" => await UnitAsync(tenantId, change, p, at, ct),
            "category" => await CategoryAsync(tenantId, change, p, at, ct),
            "brand" => await BrandAsync(tenantId, change, p, at, ct),
            "price_list" => await PriceListAsync(tenantId, change, p, at, ct),
            "price" => await PriceAsync(tenantId, change, p, ct),
            "product" => await ProductAsync(tenantId, change, p, at, ct),
            _ => null, // a kind this app version doesn't know yet: skip it
        };
    }

    private async Task<string?> UnitAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = (await units.ListAsync(tenantId, ct)).FirstOrDefault(u => u.Id == c.Id);
        if (local is null)
        {
            local = new UnitOfMeasure(c.Id, tenantId, Text(p, "code") ?? "?", Text(p, "name") ?? "?", Int(p, "decimalPlaces"), at);
            units.Add(local);
        }
        else if (local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        local.ApplyRemote(Text(p, "name") ?? local.Name, Int(p, "decimalPlaces"), Bool(p, "isActive") ?? true, c.RowVersion, at);
        return null;
    }

    private async Task<string?> CategoryAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var all = await categories.ListAsync(tenantId, ct);
        var local = all.FirstOrDefault(x => x.Id == c.Id);
        if (local is not null && local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        Category? parent = null;
        if (Id(p, "parentId") is { } parentId && (parent = all.FirstOrDefault(x => x.Id == parentId)) is null)
        {
            return "Waiting for its parent category.";
        }

        var name = Text(p, "name") ?? "?";
        if (local is null)
        {
            local = new Category(c.Id, tenantId, name, parent, at);
            categories.Add(local);
        }

        local.ApplyRemote(name, parent, Bool(p, "isActive") ?? true, c.RowVersion, at);
        return null;
    }

    private async Task<string?> BrandAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = (await brands.ListAsync(tenantId, ct)).FirstOrDefault(x => x.Id == c.Id);
        var name = Text(p, "name") ?? "?";
        if (local is null)
        {
            local = new Brand(c.Id, tenantId, name, at);
            brands.Add(local);
        }
        else if (local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        local.ApplyRemote(name, Bool(p, "isActive") ?? true, c.RowVersion, at);
        return null;
    }

    private async Task<string?> PriceListAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        // Price lists never change after they are made; ids are the same on every device (SeedIds).
        if ((await priceLists.ListAsync(tenantId, ct)).Any(x => x.Id == c.Id))
        {
            return null;
        }

        priceLists.Add(new PriceList(c.Id, tenantId, Text(p, "code") ?? PriceList.DefaultCode, Text(p, "name") ?? "Prices", Id(p, "branchId"), at));
        return null;
    }

    private async Task<string?> PriceAsync(Guid tenantId, SyncChangeDto c, JsonElement p, CancellationToken ct)
    {
        if (Id(p, "productId") is not { } productId || Id(p, "priceListId") is not { } listId || Id(p, "unitId") is not { } unitId)
        {
            return "The price does not say which product, unit and price list it is for.";
        }

        if ((await prices.ListForProductsAsync([productId], ct)).Any(x => x.Id == c.Id))
        {
            return null; // prices are append-only: a new price is a new row
        }

        if (await products.GetAsync(productId, ct) is null)
        {
            return "Waiting for its product.";
        }

        if ((await priceLists.ListAsync(tenantId, ct)).All(x => x.Id != listId))
        {
            return "Waiting for its price list.";
        }

        var amount = Bool(p, "usesDefault") == true || p.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.Null
            ? (Money?)null
            : new Money(Decimal(p, "amount"));
        var created = Time(p, "createdAt") ?? DateTimeOffset.UtcNow;
        prices.Add(new ProductPrice(c.Id, tenantId, listId, productId, unitId, amount, Time(p, "effectiveFrom") ?? created, created, Id(p, "createdBy")));
        return null;
    }

    private async Task<string?> ProductAsync(Guid tenantId, SyncChangeDto c, JsonElement p, DateTimeOffset at, CancellationToken ct)
    {
        var local = await products.GetAsync(c.Id, ct);
        if (local is not null && local.RowVersion >= c.RowVersion)
        {
            return null;
        }

        if (!Enum.TryParse<ProductType>(Text(p, "type"), out var type) || Id(p, "baseUnitId") is not { } baseUnit
            || Id(p, "taxCategoryId") is not { } taxCategory)
        {
            return "The product record is incomplete.";
        }

        var packs = Items(p, "units").Where(u => Id(u, "unitId") is not null)
            .Select(u => (Id(u, "unitId")!.Value, new Quantity(Decimal(u, "quantityInBase")))).ToList();
        var codes = Items(p, "barcodes").Where(b => Text(b, "code") is not null && Id(b, "unitId") is not null)
            .Select(b => (Text(b, "code")!, Id(b, "unitId")!.Value)).ToList();
        var remote = new RemoteProduct(Text(p, "sku") ?? string.Empty, Text(p, "name") ?? "?", Text(p, "receiptName"), type, baseUnit, taxCategory,
            Id(p, "categoryId"), Id(p, "brandId"), Bool(p, "allowPriceOverride") ?? false, Bool(p, "scPwdQualified") ?? false, Bool(p, "bnpc") ?? false,
            Bool(p, "returnable") ?? true, Bool(p, "isActive") ?? true, packs, codes);

        // Everything it points to must be here first (it usually is: those records come earlier in the download).
        var unitIds = (await units.ListAsync(tenantId, ct)).Select(u => u.Id).ToHashSet();
        if (!unitIds.Contains(baseUnit) || packs.Any(u => !unitIds.Contains(u.Item1)))
        {
            return "Waiting for one of its units.";
        }

        if ((await taxes.ListCategoriesAsync(tenantId, ct)).All(x => x.Id != taxCategory))
        {
            return "Its tax category is not on this device.";
        }

        if (remote.CategoryId is { } cat && (await categories.ListAsync(tenantId, ct)).All(x => x.Id != cat))
        {
            return "Waiting for its category.";
        }

        if (remote.BrandId is { } brand && (await brands.ListAsync(tenantId, ct)).All(x => x.Id != brand))
        {
            return "Waiting for its brand.";
        }

        var sku = CatalogText.Sku(remote.Sku);
        if (await products.GetBySkuAsync(tenantId, sku, ct) is { } bySku && bySku.Id != c.Id)
        {
            return $"SKU {sku} is already used by {bySku.Name} on this device. Change one of them on the portal.";
        }

        foreach (var (code, _) in codes)
        {
            var normalized = BarcodeRules.Normalize(code);
            if (await products.FindByBarcodeAsync(tenantId, normalized, ct) is { } byCode && byCode.Id != c.Id)
            {
                return $"Barcode {normalized} is already used by {byCode.Name} on this device. Change one of them on the portal.";
            }
        }

        if (local is null)
        {
            local = new Product(c.Id, tenantId, sku, remote.Name, remote.ReceiptName, type, baseUnit, taxCategory, remote.CategoryId, remote.BrandId,
                remote.AllowPriceOverride, Time(p, "createdAt") ?? at);
            local.ApplyRemote(remote, c.RowVersion, at);
            products.Add(local);
        }
        else
        {
            local.ApplyRemote(remote, c.RowVersion, at);
        }

        return null;
    }

    private static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Guid? Id(JsonElement root, string name) =>
        Text(root, name) is { } t && Guid.TryParse(t, out var g) && g != Guid.Empty ? g : null;

    private static bool? Bool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static int Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    private static decimal Decimal(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;

    private static DateTimeOffset? Time(JsonElement root, string name) =>
        Text(root, name) is { } t && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d.ToUniversalTime()
            : null;
}
