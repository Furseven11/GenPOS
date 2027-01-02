using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Compliance;

/// <summary>What the owner enters for one terminal after BIR accreditation and the PTU.</summary>
/// <param name="PercentageTax">Non-VAT sellers only: the seller pays percentage tax (Section 116). When false (for example the 8%
/// income tax option) every sale is printed as EXEMPT.</param>
public sealed record TerminalRegistrationDetails(
    string SellerName,
    string SellerAddress,
    bool VatRegistered,
    string Tin,
    string? BusinessStyle,
    string SupplierName,
    string SupplierAddress,
    string SupplierTin,
    string AccreditationNumber,
    DateOnly? AccreditationValidFrom,
    DateOnly? AccreditationValidUntil,
    string PtuNumber,
    DateOnly? PtuDate,
    string Min,
    string SerialNumber,
    string? FooterText,
    bool PercentageTax = true);

/// <summary>
/// A terminal's BIR registration (append-only, effective-dated: a change writes a new row). Until a complete
/// registration is in force, documents carry the "not yet registered" header and are never titled as registered ones.
/// </summary>
public sealed class TerminalRegistration : Entity, ITenantOwned
{
    public TerminalRegistration(Guid id, Guid tenantId, Guid branchId, Guid deviceId, TerminalRegistrationDetails details,
        DateTimeOffset effectiveFrom, DateTimeOffset createdAt, Guid? createdBy, bool cleared = false,
        string? cancelledReference = null)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(details);
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        Cleared = cleared;
        SellerName = Guard.Optional(details.SellerName, "Registered name", 120) ?? string.Empty;
        SellerAddress = Guard.Optional(details.SellerAddress, "Registered address", 200) ?? string.Empty;
        VatRegistered = details.VatRegistered;
        Tin = TinText(details.Tin, "TIN") ?? string.Empty;
        BusinessStyle = Guard.Optional(details.BusinessStyle, "Business style", 120);
        SupplierName = Guard.Optional(details.SupplierName, "Supplier name", 120) ?? string.Empty;
        SupplierAddress = Guard.Optional(details.SupplierAddress, "Supplier address", 200) ?? string.Empty;
        SupplierTin = TinText(details.SupplierTin, "Supplier TIN") ?? string.Empty;
        AccreditationNumber = Guard.Optional(details.AccreditationNumber, "Accreditation number", 60) ?? string.Empty;
        AccreditationValidFrom = details.AccreditationValidFrom;
        AccreditationValidUntil = details.AccreditationValidUntil;
        PtuNumber = Guard.Optional(details.PtuNumber, "PTU number", 60) ?? string.Empty;
        PtuDate = details.PtuDate;
        Min = Guard.Optional(details.Min, "MIN", 40) ?? string.Empty;
        SerialNumber = Guard.Optional(details.SerialNumber, "Serial number", 60) ?? string.Empty;
        FooterText = Guard.Optional(details.FooterText, "Footer", 300);
        PercentageTax = details.PercentageTax;
        CancelledReference = Guard.Optional(cancelledReference, "Cancellation reference", 100);
        EffectiveFrom = Guard.Utc(effectiveFrom, nameof(effectiveFrom));
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        CreatedBy = createdBy;
    }

    private TerminalRegistration() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    /// <summary>A row that removes the registration (e.g. test details taken off again).</summary>
    public bool Cleared { get; private set; }

    /// <summary>
    /// On a cleared row: the BIR's cancellation letter or reference. A counter that printed registered documents can only be
    /// cleared with one, and it can't sell again until it is registered again.
    /// </summary>
    public string? CancelledReference { get; private set; }

    /// <summary>The registration was cancelled with the BIR after registered documents were printed.</summary>
    public bool IsCancelled => Cleared && CancelledReference is not null;

    public string SellerName { get; private set; } = string.Empty;

    public string SellerAddress { get; private set; } = string.Empty;

    public bool VatRegistered { get; private set; }

    /// <summary>Non-VAT sellers: pays percentage tax. False = sales are printed as EXEMPT. Not used for VAT sellers.</summary>
    public bool PercentageTax { get; private set; } = true;

    /// <summary>TIN with the 5-digit branch code, e.g. 123-456-789-00000.</summary>
    public string Tin { get; private set; } = string.Empty;

    public string? BusinessStyle { get; private set; }

    public string SupplierName { get; private set; } = string.Empty;

    public string SupplierAddress { get; private set; } = string.Empty;

    public string SupplierTin { get; private set; } = string.Empty;

    public string AccreditationNumber { get; private set; } = string.Empty;

    public DateOnly? AccreditationValidFrom { get; private set; }

    public DateOnly? AccreditationValidUntil { get; private set; }

    public string PtuNumber { get; private set; } = string.Empty;

    public DateOnly? PtuDate { get; private set; }

    public string Min { get; private set; } = string.Empty;

    public string SerialNumber { get; private set; } = string.Empty;

    public string? FooterText { get; private set; }

    public DateTimeOffset EffectiveFrom { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }

    /// <summary>All fields the registered layout prints are filled in.</summary>
    public bool IsComplete => !Cleared && new[]
    {
        SellerName, SellerAddress, Tin, SupplierName, SupplierAddress, SupplierTin, AccreditationNumber, PtuNumber, Min, SerialNumber,
    }.All(v => !string.IsNullOrWhiteSpace(v)) && PtuDate is not null;

    public TerminalRegistrationDetails Details => new(SellerName, SellerAddress, VatRegistered, Tin, BusinessStyle, SupplierName,
        SupplierAddress, SupplierTin, AccreditationNumber, AccreditationValidFrom, AccreditationValidUntil, PtuNumber, PtuDate, Min,
        SerialNumber, FooterText, PercentageTax);

    /// <summary>What a registration saved from now on must also have (older rows keep their layout; see <see cref="IsComplete"/>).</summary>
    public static IReadOnlyList<string> StrictlyMissing(TerminalRegistrationDetails d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var missing = new List<string>();
        if (!HasBranchCode(d.Tin))
        {
            missing.Add("TIN with the 5-digit branch code (14 digits)");
        }

        if (!HasBranchCode(d.SupplierTin))
        {
            missing.Add("Supplier TIN with the 5-digit branch code (14 digits)");
        }

        if (d.AccreditationValidFrom is null)
        {
            missing.Add("Accreditation date issued");
        }

        if (d.AccreditationValidUntil is null)
        {
            missing.Add("Accreditation valid until");
        }

        return missing;
    }

    private static bool HasBranchCode(string? tin) => (tin ?? string.Empty).Count(char.IsAsciiDigit) == 14;

    /// <summary>TIN as digits with dashes: 9 digits plus an optional 3- or 5-digit branch code (123-456-789-00000).</summary>
    public static string? TinText(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (value.Any(c => !char.IsAsciiDigit(c) && c != '-' && c != ' ') || digits.Length is not (9 or 12 or 14))
        {
            throw new DomainException($"{name}: enter 9 digits and the branch code, e.g. 123-456-789-00000.");
        }

        var branch = digits.Length > 9 ? "-" + digits[9..] : string.Empty;
        return $"{digits[..3]}-{digits[3..6]}-{digits[6..9]}{branch}";
    }
}
