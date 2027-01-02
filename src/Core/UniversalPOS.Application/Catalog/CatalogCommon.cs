using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Application.Catalog;

/// <summary>Outbox event types of the catalog. Payloads carry row_version for server-wins sync later.</summary>
public static class CatalogEvents
{
    public const string UnitUpserted = "catalog.unit.upserted";
    public const string CategoryUpserted = "catalog.category.upserted";
    public const string BrandUpserted = "catalog.brand.upserted";
    public const string TaxCategoryCreated = "catalog.tax_category.created";
    public const string TaxRateAdded = "catalog.tax_rate.added";
    public const string PriceListCreated = "catalog.price_list.created";
    public const string ProductCreated = "catalog.product.created";
    public const string ProductUpdated = "catalog.product.updated";
    public const string PriceSet = "catalog.price.set";
    public const string TaxSettingsUpdated = "organization.tax_settings.updated";
}

/// <summary>
/// Ids for seeded configuration (units, tax categories, the default price list) derived from the business id and a
/// name, so every device of the same business seeds the same rows and they merge when sync arrives. Shaped as UUID v7.
/// </summary>
public static class SeedIds
{
    /// <summary>The same id on every counter and on the portal, so a unit made in two places is one unit.</summary>
    public static Guid Unit(Guid tenantId, string code) => For(tenantId, "unit:" + code);

    public static Guid For(Guid tenantId, string name)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId:N}/{name}"));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x70); // version 7 (big-endian layout below)
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes, bigEndian: true);
    }
}

internal static class CatalogPayloads
{
    public static object Product(Product p) => new
    {
        p.Id,
        p.TenantId,
        p.Sku,
        p.Name,
        p.ReceiptName,
        Type = p.Type.ToString(),
        p.BaseUnitId,
        p.TaxCategoryId,
        p.CategoryId,
        p.BrandId,
        p.AllowPriceOverride,
        p.ScPwdQualified,
        p.Bnpc,
        p.Returnable,
        Areas = p.Areas.ToString(),
        SoldAt = p.SoldAtKey is null ? null : p.SoldAt, // set on the portal only; the server keeps its own (docs/SPRINT-44.md)
        p.ImageFile,
        SerialTracking = p.SerialTracking.ToString(),
        p.Specs,
        p.WarrantyReplaceDays,
        p.WarrantyMonths,
        WarrantyBy = p.WarrantyBy?.ToString(),
        p.IsActive,
        Units = p.Units.Select(u => new { u.UnitId, QuantityInBase = u.QuantityInBase.Value }),
        Barcodes = p.Barcodes.Select(b => new { b.Code, b.UnitId }),
        p.RowVersion,
        p.UpdatedAt,
    };

    /// <param name="p">The list; one of a service says so, and the server sends it on under its own name (docs/SPRINT-39.md).</param>
    public static object PriceList(PriceList p) => new { p.Id, p.TenantId, p.Code, p.Name, p.BranchId, Area = AreaOf(p.Area) };

    private static string? AreaOf(BusinessArea area) => area == BusinessArea.None ? null : area.ToString();

    public static object Price(ProductPrice p, PriceList? list = null) => new
    {
        p.Id,
        p.TenantId,
        p.PriceListId,
        p.ProductId,
        p.UnitId,
        Area = AreaOf(list?.Area ?? BusinessArea.None),
        Amount = p.Amount?.Amount,
        UsesDefault = p.Amount is null,
        p.EffectiveFrom,
        p.CreatedAt,
        p.CreatedBy,
    };

    public static object Unit(UnitOfMeasure u) => new { u.Id, u.TenantId, u.Code, u.Name, u.DecimalPlaces, u.IsActive, u.RowVersion, u.UpdatedAt };

    public static object Category(Category c) => new
    {
        c.Id,
        c.TenantId,
        c.Name,
        c.ParentId,
        c.Depth,
        c.WarrantyReplaceDays,
        c.WarrantyMonths,
        WarrantyBy = c.WarrantyBy?.ToString(),
        c.IsActive,
        Areas = c.Areas.ToString(),
        c.RowVersion,
        c.UpdatedAt,
    };

    public static object Brand(Brand b) => new { b.Id, b.TenantId, b.Name, b.IsActive, b.RowVersion, b.UpdatedAt };
}

internal static class CatalogGuard
{
    /// <summary>Runs a domain change and turns rule violations into messages for the user.</summary>
    public static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }

    public static void Rule(Action change) => Rule(() =>
    {
        change();
        return true;
    });

    public static AuditEntry Audit(Actor actor, string action, string entityType, Guid entityId, object values, object? oldValues = null) =>
        new(action, entityType, entityId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            oldValues is null ? null : AuditJson.Of(oldValues), AuditJson.Of(new { values, approvedBy = actor.ApprovedBy }));
}
