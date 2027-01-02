using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Compliance;

/// <summary>The special discount the cashier applies at the till, with the beneficiary's details as shown on their ID.</summary>
/// <param name="Others">More beneficiaries on the same bill (Sprint 08e Step 3 group bills), same discount type.</param>
/// <param name="Split">How a group shares the discount; None = one beneficiary, every qualified item.</param>
/// <param name="Diners">Pro-rata: how many people ate, beneficiaries included.</param>
/// <param name="ChildName">Solo parents: the child's name, for the BIR's solo parent sales book (optional).</param>
/// <param name="ChildBirthDate">Solo parents: the child's birth date (optional).</param>
public sealed record SpecialDiscountInput(string TypeCode, string Name, string IdNumber, string? Tin = null,
    IReadOnlyList<BeneficiaryInput>? Others = null, GroupSplit Split = GroupSplit.None, int Diners = 0,
    string? ChildName = null, DateOnly? ChildBirthDate = null)
{
    /// <summary>Everyone on the bill, first beneficiary first.</summary>
    public IReadOnlyList<BeneficiaryInput> People => [new BeneficiaryInput(Name, IdNumber, Tin), .. Others ?? []];
}

/// <summary>A beneficiary's name, ID number and optional TIN as on the ID.</summary>
public sealed record BeneficiaryInput(string Name, string IdNumber, string? Tin = null);

/// <summary>One beneficiary of a special-discount sale, checked and looked up.</summary>
public sealed record SpecialPerson(string Name, string NormalizedId, string IdText, string IdLookup, string? Tin, DiscountBeneficiary? Existing);

/// <summary>The buyer's details printed on the document (asked at or above the configured amount).</summary>
public sealed record BuyerInput(string? Name, string? Address, string? Tin);

/// <summary>A special discount worked out for a sale: the rule, the request for the sale math and the beneficiary.</summary>
public sealed record SpecialResolution(
    SpecialDiscountRule Rule,
    SpecialDiscountRequest Request,
    string Name,
    string NormalizedId,
    string IdText,
    string IdLookup,
    string? Tin,
    DiscountBeneficiary? Existing,
    decimal BnpcUsedThisWeek,
    IReadOnlyList<SpecialPerson>? Others = null,
    string? ChildName = null,
    DateOnly? ChildBirthDate = null)
{
    /// <summary>Everyone on the bill, first beneficiary first.</summary>
    public IReadOnlyList<SpecialPerson> People => [new SpecialPerson(Name, NormalizedId, IdText, IdLookup, Tin, Existing), .. Others ?? []];

    public bool IsGroup => Request.Split != GroupSplit.None;
}

/// <summary>Checks a special-discount entry against the rules in force and finds the beneficiary's weekly BNPC purchases.</summary>
public sealed class SpecialDiscountResolver(
    ComplianceService compliance,
    IDiscountBeneficiaryRepository beneficiaries,
    ISaleRepository sales,
    IBranchRepository branches,
    IClock clock)
{
    internal async Task<SpecialResolution> ResolveAsync(Actor actor, SpecialDiscountInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var settings = await compliance.SettingsAsync(actor.TenantId, ct);
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);
        var now = clock.UtcNow;
        var rule = settings.Active(StoreTime.Day(now, zone)).FirstOrDefault(r =>
                       string.Equals(r.Code, input.TypeCode?.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw new ValidationException($"The {input.TypeCode} discount is not switched on.");
        if (input.Split is not (GroupSplit.None or GroupSplit.ProRata or GroupSplit.PickItems))
        {
            throw new ValidationException("Choose how the group shares the discount.");
        }

        var people = new List<SpecialPerson>();
        foreach (var p in input.People)
        {
            var person = await PersonAsync(actor.TenantId, rule, p, ct);
            if (people.Any(x => x.NormalizedId == person.NormalizedId))
            {
                throw new ValidationException($"{rule.IdLabel} {person.IdText} is entered twice on this bill.");
            }

            people.Add(person);
        }

        // Group bills (food service) take no BNPC discount: that rate is for groceries with a weekly cap per person.
        var group = input.Split != GroupSplit.None;
        var first = people[0];
        var used = 0m;
        if (!group && first.Existing is not null && rule.BnpcPercent > 0)
        {
            var (from, to) = StoreTime.Week(now, zone);
            used = await sales.BnpcPurchasesAsync([first.Existing.Id], from, to, ct);
        }

        var request = SpecialDiscountRequest.From(rule, new Money(used)) with
        {
            Split = input.Split,
            Beneficiaries = people.Count,
            Diners = input.Split == GroupSplit.ProRata ? input.Diners : 0,
        };
        if (group)
        {
            request = request with { BnpcPercent = 0, BnpcCapRemaining = Money.Zero };
        }

        try
        {
            request.ValidateGroup();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        var childName = string.IsNullOrWhiteSpace(input.ChildName) ? null : input.ChildName.Trim();
        if (childName is { Length: > 100 })
        {
            throw new ValidationException("The child's name is too long (100 characters at most).");
        }

        if (input.ChildBirthDate is { } birth && (birth > StoreTime.Day(now, zone) || birth.Year < 1900))
        {
            throw new ValidationException("Check the child's birth date.");
        }

        return new SpecialResolution(rule, request, first.Name, first.NormalizedId, first.IdText, first.IdLookup, first.Tin, first.Existing, used,
            people.Skip(1).ToList(), rule.AsksChild() ? childName : null, rule.AsksChild() ? input.ChildBirthDate : null);
    }

    private async Task<SpecialPerson> PersonAsync(Guid tenantId, SpecialDiscountRule rule, BeneficiaryInput input, CancellationToken ct)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is < 2 or > 100)
        {
            throw new ValidationException("Enter the beneficiary's name as on the ID.");
        }

        string id;
        try
        {
            id = DiscountBeneficiary.NormalizeId(input.IdNumber);
        }
        catch (DomainException ex)
        {
            throw new ValidationException($"{rule.IdLabel}: {ex.Message}", ex);
        }

        var tin = string.IsNullOrWhiteSpace(input.Tin) ? null : ComplianceService.NormalizeTin(input.Tin, "TIN");
        var lookup = await compliance.LookupAsync(rule.Code, id, ct);
        var existing = await beneficiaries.FindAsync(tenantId, rule.Code.ToUpperInvariant(), lookup, ct);
        var idText = input.IdNumber.Trim();
        if (idText.Length > 40)
        {
            throw new ValidationException($"{rule.IdLabel}: at most 40 characters.");
        }

        return new SpecialPerson(name, id, idText, lookup, tin, existing);
    }
}
