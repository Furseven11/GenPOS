using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Compliance;

/// <summary>The special discount the cashier applies at the till, with the beneficiary's details as shown on their ID.</summary>
public sealed record SpecialDiscountInput(string TypeCode, string Name, string IdNumber, string? Tin = null);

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
    decimal BnpcUsedThisWeek);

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
        var existing = await beneficiaries.FindAsync(actor.TenantId, rule.Code.ToUpperInvariant(), lookup, ct);
        var used = 0m;
        if (existing is not null && rule.BnpcPercent > 0)
        {
            var (from, to) = StoreTime.Week(now, zone);
            used = await sales.BnpcPurchasesAsync([existing.Id], from, to, ct);
        }

        var idText = input.IdNumber.Trim();
        if (idText.Length > 40)
        {
            throw new ValidationException($"{rule.IdLabel}: at most 40 characters.");
        }

        return new SpecialResolution(rule, SpecialDiscountRequest.From(rule, new Money(used)), name, id, idText, lookup, tin, existing, used);
    }
}
