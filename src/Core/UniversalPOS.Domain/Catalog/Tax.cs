using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Catalog;

public enum TaxKind
{
    /// <summary>VATable: the price includes VAT at the category's rate.</summary>
    Vat = 1,

    /// <summary>VAT-exempt sale (e.g. unprocessed agricultural products, books).</summary>
    VatExempt = 2,

    /// <summary>Zero-rated sale (0 % VAT, e.g. certain export sales).</summary>
    ZeroRated = 3,
}

/// <summary>How a product is taxed. The rate is configuration (<see cref="TaxRate"/>), never a constant in code.</summary>
public sealed class TaxCategory : AuditableEntity, ITenantOwned
{
    public TaxCategory(Guid id, Guid tenantId, string code, string name, TaxKind kind, DateTimeOffset createdAt)
        : base(id, createdAt, null)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Code = Guard.Code(code, "Tax category code");
        Name = Guard.Required(name, "Tax category name", 100);
        Kind = kind;
    }

    private TaxCategory() { }

    public Guid TenantId { get; private set; }

    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public TaxKind Kind { get; private set; }
}

/// <summary>
/// One effective-dated rate of a tax category (append-only). The rate in force at a moment is the row with the
/// latest <see cref="EffectiveFrom"/> not after it. Rate is a fraction: 0.12 = 12 %.
/// </summary>
public sealed class TaxRate : Entity, ITenantOwned
{
    public TaxRate(Guid id, Guid tenantId, Guid taxCategoryId, decimal rate, DateTimeOffset effectiveFrom, DateTimeOffset createdAt,
        Guid? createdBy = null)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        TaxCategoryId = Guard.NotEmpty(taxCategoryId, nameof(taxCategoryId));
        if (rate is < 0m or >= 1m || decimal.Round(rate, 4) != rate)
        {
            throw new DomainException("Tax rate must be a fraction from 0 to below 1 with at most 4 decimals (0.12 = 12 %).");
        }

        Rate = rate;
        EffectiveFrom = Guard.Utc(effectiveFrom, nameof(effectiveFrom));
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        CreatedBy = createdBy;
    }

    private TaxRate() { }

    public Guid TenantId { get; private set; }

    public Guid TaxCategoryId { get; private set; }

    public decimal Rate { get; private set; }

    public DateTimeOffset EffectiveFrom { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }

    /// <summary>The rate in force at <paramref name="at"/>, or null when none has started yet.</summary>
    public static TaxRate? InForce(IEnumerable<TaxRate> rates, DateTimeOffset at) =>
        rates.Where(r => r.EffectiveFrom <= at).OrderByDescending(r => r.EffectiveFrom).ThenByDescending(r => r.CreatedAt).FirstOrDefault();
}

/// <summary>
/// Tax categories seeded for every business, with their first rate. These are starting configuration: the owner
/// can add a new rate with a later effective date without a new app version.
/// </summary>
public static class DefaultTaxCategories
{
    public const string Vat = "VAT";
    public const string VatExempt = "VAT-EXEMPT";
    public const string ZeroRated = "ZERO-RATED";

    /// <summary>12 % VAT under RA 9337, in force since 1 February 2006.</summary>
    public static IReadOnlyList<(string Code, string Name, TaxKind Kind, decimal Rate, DateTimeOffset EffectiveFrom)> All { get; } =
    [
        (Vat, "VATable", TaxKind.Vat, 0.12m, new DateTimeOffset(2006, 1, 31, 16, 0, 0, TimeSpan.Zero)),
        (VatExempt, "VAT-exempt", TaxKind.VatExempt, 0m, new DateTimeOffset(2006, 1, 31, 16, 0, 0, TimeSpan.Zero)),
        (ZeroRated, "Zero-rated", TaxKind.ZeroRated, 0m, new DateTimeOffset(2006, 1, 31, 16, 0, 0, TimeSpan.Zero)),
    ];
}
