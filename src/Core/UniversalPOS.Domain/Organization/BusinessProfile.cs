using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Organization;

/// <summary>
/// Legal identity of the tenant's business. Currency and time zone are configuration
/// (defaults PHP / Asia/Manila), never hardcoded in business logic.
/// </summary>
public sealed class BusinessProfile : AuditableEntity, ITenantOwned
{
    public const string DefaultCurrency = "PHP";
    public const string DefaultTimeZone = "Asia/Manila";

    public BusinessProfile(
        Guid id,
        Guid tenantId,
        string legalName,
        string? tradeName,
        string? businessType,
        DateTimeOffset createdAt,
        string currencyCode = DefaultCurrency,
        string timeZone = DefaultTimeZone,
        Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        LegalName = Guard.Required(legalName, "Business name", 200);
        TradeName = Guard.Optional(tradeName, nameof(tradeName), 200);
        BusinessType = Guard.Optional(businessType, nameof(businessType), 100);
        CurrencyCode = ValidCurrency(currencyCode);
        TimeZone = Guard.Required(timeZone, nameof(timeZone), 64);
    }

    private BusinessProfile() { }

    public Guid TenantId { get; private set; }

    public string LegalName { get; private set; } = null!;

    public string? TradeName { get; private set; }

    public string? BusinessType { get; private set; }

    public string CurrencyCode { get; private set; } = DefaultCurrency;

    public string TimeZone { get; private set; } = DefaultTimeZone;

    /// <summary>Name shown to customers: trade name if set, else legal name.</summary>
    public string DisplayName => TradeName ?? LegalName;

    public void Update(string legalName, string? tradeName, string? businessType, DateTimeOffset now)
    {
        LegalName = Guard.Required(legalName, "Business name", 200);
        TradeName = Guard.Optional(tradeName, nameof(tradeName), 200);
        BusinessType = Guard.Optional(businessType, nameof(businessType), 100);
        Touch(now);
    }

    private static string ValidCurrency(string? code)
    {
        var c = Guard.Required(code, "currencyCode", 3).ToUpperInvariant();
        return c.Length == 3 && c.All(char.IsAsciiLetterUpper)
            ? c
            : throw new DomainException("currencyCode must be a 3-letter ISO 4217 code.");
    }
}
