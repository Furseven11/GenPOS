using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Compliance;

/// <summary>Which rule gave a sale line its special discount.</summary>
public enum SpecialDiscountKind
{
    /// <summary>Items flagged "SC/PWD 20 %" (medicines and the like): the main rate, VAT exemption if the rule says so.</summary>
    Qualified = 1,

    /// <summary>Basic necessities and prime commodities: a smaller rate on a weekly purchase cap, no VAT exemption.</summary>
    Bnpc = 2,
}

/// <summary>
/// One special-discount type in the versioned settings (never constants in code). Rates are percents (20 = 20 %).
/// </summary>
/// <param name="Code">Stable code, e.g. SC, PWD, SOLO, NAAC, MOV.</param>
/// <param name="QualifiedPercent">Rate on items flagged SC/PWD qualified; 0 = none.</param>
/// <param name="VatExempt">The qualified items are sold without VAT (VAT removed before the discount).</param>
/// <param name="BnpcPercent">Rate on BNPC items; 0 = none.</param>
/// <param name="BnpcWeeklyCap">Most purchases per beneficiary per week that get the BNPC rate (₱2,500 under JAO 24-02).</param>
/// <param name="IdLabel">What the ID is called on screen and on the document (OSCA ID, PWD ID…).</param>
public sealed record SpecialDiscountRule(
    string Code,
    string Name,
    bool Enabled,
    decimal QualifiedPercent,
    bool VatExempt,
    decimal BnpcPercent,
    decimal BnpcWeeklyCap,
    string IdLabel,
    bool TinAsked,
    DateOnly? EffectiveFrom)
{
    /// <summary>Solo parents: the BIR's sales book also asks for the child.</summary>
    public bool AsksChild() => string.Equals(Code, "SOLO", StringComparison.OrdinalIgnoreCase);

    public void Validate()
    {
        Guard.Code(Code, "Discount code");
        Guard.Required(Name, "Discount name", 50);
        Guard.Required(IdLabel, "ID label", 30);
        if (QualifiedPercent is < 0 or > 100 || BnpcPercent is < 0 or > 100)
        {
            throw new DomainException($"{Name}: rates are 0 to 100 %.");
        }

        if (BnpcWeeklyCap < 0)
        {
            throw new DomainException($"{Name}: the weekly cap can't be negative.");
        }
    }
}

/// <summary>
/// BIR and special-discount settings (business_settings key "discounts"). Defaults follow docs/COMPLIANCE-PH.md and are
/// to be confirmed with the owner's tax practitioner.
/// </summary>
public sealed record ComplianceSettings(IReadOnlyList<SpecialDiscountRule> Rules, decimal BuyerDetailsThreshold, int ReturnWindowDays)
{
    public static ComplianceSettings Default { get; } = new(
        [
            new("SC", "Senior citizen", true, 20m, true, 5m, 2500m, "OSCA ID", true, new DateOnly(2024, 3, 25)),
            new("PWD", "Person with disability", true, 20m, true, 5m, 2500m, "PWD ID", true, new DateOnly(2024, 3, 25)),
            new("SOLO", "Solo parent", false, 10m, true, 0m, 0m, "Solo parent ID", false, null),
            new("NAAC", "National athlete / coach", false, 20m, true, 0m, 0m, "NAAC ID", false, null),
            new("MOV", "Medal of Valor awardee", false, 20m, true, 0m, 0m, "MOV ID", false, null),
        ],
        1000m,
        30);

    public SpecialDiscountRule? Find(string? code) =>
        Rules.FirstOrDefault(r => string.Equals(r.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    public IEnumerable<SpecialDiscountRule> Active(DateOnly today) =>
        Rules.Where(r => r.Enabled && (r.EffectiveFrom is null || r.EffectiveFrom <= today));

    public void Validate()
    {
        if (Rules.Count == 0 || Rules.Select(r => r.Code.ToUpperInvariant()).Distinct().Count() != Rules.Count)
        {
            throw new DomainException("Each special discount needs its own code.");
        }

        foreach (var r in Rules)
        {
            r.Validate();
        }

        if (BuyerDetailsThreshold < 0)
        {
            throw new DomainException("The buyer-details amount can't be negative.");
        }

        if (ReturnWindowDays is < 0 or > 366)
        {
            throw new DomainException("The return window is 0 to 366 days.");
        }
    }
}

/// <summary>How a group bill shares the SC/PWD discount (Sprint 08e Step 3).</summary>
public enum GroupSplit
{
    /// <summary>One beneficiary; every qualified item gets the discount (the store default).</summary>
    None = 0,

    /// <summary>Qualified items get the discount on beneficiaries ÷ diners of their amount.</summary>
    ProRata = 1,

    /// <summary>Only the items (and quantities) ticked for each beneficiary get the discount.</summary>
    PickItems = 2,
}

/// <summary>The special discount a sale applies, worked out from a rule and the beneficiary's remaining weekly cap.</summary>
/// <param name="Split">Group method (Sprint 08e Step 3); <see cref="GroupSplit.None"/> = one beneficiary, whole qualified items.</param>
/// <param name="Beneficiaries">How many beneficiaries share the bill (1 when not a group).</param>
/// <param name="Diners">Pro-rata only: how many people ate (beneficiaries included).</param>
public sealed record SpecialDiscountRequest(string TypeCode, decimal QualifiedPercent, bool VatExempt, decimal BnpcPercent, Money BnpcCapRemaining,
    GroupSplit Split = GroupSplit.None, int Beneficiaries = 1, int Diners = 0)
{
    public const int MaxBeneficiaries = 20;

    public const int MaxDiners = 500;

    /// <summary>The part of a qualified item's amount that gets the discount under pro-rata (1 otherwise).</summary>
    public decimal ProRataShare => Split == GroupSplit.ProRata && Diners > 0 ? Math.Min(1m, (decimal)Beneficiaries / Diners) : 1m;

    public void ValidateGroup()
    {
        if (Beneficiaries < 1 || Beneficiaries > MaxBeneficiaries)
        {
            throw new DomainException($"A bill can have 1 to {MaxBeneficiaries} SC/PWD beneficiaries.");
        }

        if (Split == GroupSplit.None && Beneficiaries > 1)
        {
            throw new DomainException("Several beneficiaries share a bill pro-rata or by picking items.");
        }

        if (Split == GroupSplit.ProRata && (Diners < Beneficiaries || Diners > MaxDiners))
        {
            throw new DomainException($"Diners must be at least the number of beneficiaries ({Beneficiaries}) and at most {MaxDiners}.");
        }
    }

    public static SpecialDiscountRequest From(SpecialDiscountRule rule, Money bnpcPurchasesThisWeek)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var remaining = Math.Max(0m, rule.BnpcWeeklyCap - bnpcPurchasesThisWeek.Amount);
        return new SpecialDiscountRequest(rule.Code.ToUpperInvariant(), rule.QualifiedPercent, rule.VatExempt, rule.BnpcPercent, new Money(remaining));
    }
}

/// <summary>
/// The person a special discount was given to. ID number and TIN are stored protected (field-level AES-GCM by the
/// Infrastructure layer); <see cref="IdLookup"/> is a keyed hash so the same ID is found again without decrypting.
/// </summary>
public sealed class DiscountBeneficiary : Entity, ITenantOwned
{
    public DiscountBeneficiary(Guid id, Guid tenantId, string typeCode, string name, string idNumberProtected, string idLookup, string idLast4,
        string? tinProtected, Guid? customerId, DateTimeOffset createdAt, Guid createdBy)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        TypeCode = Guard.Code(typeCode, "Discount type");
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        CreatedBy = Guard.NotEmpty(createdBy, nameof(createdBy));
        IdLookup = Guard.Required(idLookup, "ID lookup", 100);
        Update(name, idNumberProtected, idLast4, tinProtected, customerId);
    }

    private DiscountBeneficiary() { }

    public Guid TenantId { get; private set; }

    public string TypeCode { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string IdNumberProtected { get; private set; } = null!;

    public string IdLookup { get; private set; } = null!;

    /// <summary>Last characters of the ID, for masked lists (••••1234).</summary>
    public string IdLast4 { get; private set; } = null!;

    public string? TinProtected { get; private set; }

    /// <summary>Solo parents only (BIR's solo parent sales book): the child's name, stored protected like the ID.</summary>
    public string? ChildNameProtected { get; private set; }

    /// <summary>Solo parents only: the child's birth date (yyyy-MM-dd), stored protected.</summary>
    public string? ChildBirthProtected { get; private set; }

    public Guid? CustomerId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid CreatedBy { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public string MaskedId => "••••" + IdLast4;

    public void Update(string name, string idNumberProtected, string idLast4, string? tinProtected, Guid? customerId)
    {
        Name = Guard.Required(name, "Beneficiary name", 100);
        IdNumberProtected = Guard.Required(idNumberProtected, "ID number", 500);
        IdLast4 = Guard.Required(idLast4, "ID", 4);
        TinProtected = Guard.Optional(tinProtected, "TIN", 500);
        CustomerId = customerId == Guid.Empty ? null : customerId;
        RowVersion++;
    }

    /// <summary>Sets the solo parent's child (already protected values).</summary>
    public void SetChild(string? nameProtected, string? birthProtected)
    {
        ChildNameProtected = Guard.Optional(nameProtected, "Child's name", 500);
        ChildBirthProtected = Guard.Optional(birthProtected, "Child's birth date", 200);
        RowVersion++;
    }

    /// <summary>The ID's letters and digits only, upper-cased, so lookups match however it was keyed in (spaces, dashes).</summary>
    public static string NormalizeId(string idNumber)
    {
        var s = new string((idNumber ?? string.Empty).Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        if (s.Length is < 3 or > 40)
        {
            throw new DomainException("Enter the ID number (3 to 40 characters).");
        }

        return s;
    }

    public static string Last4(string normalizedId) => normalizedId.Length <= 4 ? normalizedId : normalizedId[^4..];
}
