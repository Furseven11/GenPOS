using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Compliance;

/// <summary>Document types in the e-journal and the terminal totals.</summary>
public static class DocumentTypes
{
    public const string Sale = "SALE";
    public const string Void = "VOID";
    public const string Return = "RETURN";
    public const string Reprint = "REPRINT";
    public const string Payment = "PAYMENT";
    public const string PaymentVoid = "PAYMENT_VOID";
    public const string CashIn = "CASH_IN";
    public const string CashOut = "CASH_OUT";
    public const string NoSale = "NO_SALE";
    public const string XReading = "X_READING";
    public const string ZReading = "Z_READING";

    public static IReadOnlyList<string> All { get; } = [Sale, Void, Return, Reprint, Payment, PaymentVoid, CashIn, CashOut, NoSale, XReading, ZReading];
}

/// <summary>
/// The BIR controls every issuing handler uses inside its unit of work: the next number of the terminal's series, the
/// terminal totals (grand total) and the e-journal entry. All three are staged with the document, so a document that
/// fails takes no number, adds nothing to the totals and leaves no journal entry.
/// </summary>
public sealed class ComplianceService(
    IDocumentSeriesRepository series,
    ITerminalTotalsRepository totals,
    ITerminalRegistrationRepository registrations,
    IEJournal journal,
    IComplianceSettingsRepository settings,
    IFieldProtector protector,
    IIdGenerator ids,
    IClock clock)
{
    internal async Task<string> NextNumberAsync(Actor actor, SeriesType type, CancellationToken ct)
    {
        var s = await series.GetAsync(actor.DeviceId, type, ct);
        if (s is null)
        {
            s = new DocumentSeries(ids.NewId(), actor.TenantId, actor.DeviceId, type);
            series.Add(s);
        }

        return s.Next();
    }

    internal async Task AddTotalsAsync(Actor actor, string documentType, Guid documentId, string documentNumber, TotalsDelta delta, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var balance = await totals.GetBalanceAsync(actor.DeviceId, ct);
        if (balance is null)
        {
            balance = new TerminalTotalBalance(ids.NewId(), actor.TenantId, actor.DeviceId, now);
            totals.Add(balance);
        }

        totals.Add(balance.Apply(ids.NewId(), actor.BranchId, documentType, documentId, documentNumber, delta, now));
    }

    internal Task JournalAsync(Actor actor, string documentType, Guid documentId, string documentNumber, ReceiptDocument document,
        CancellationToken ct) =>
        journal.AppendAsync(new EJournalInput(actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, documentType, documentId,
            documentNumber, ReceiptBuilder.JournalText(document)), ct);

    /// <summary>The terminal's registration in force at a time, only when complete (otherwise documents are unregistered).</summary>
    public async Task<TerminalRegistration?> RegistrationAsync(Guid deviceId, DateTimeOffset at, CancellationToken ct = default)
    {
        var r = await registrations.GetCurrentAsync(deviceId, at, ct);
        return r is { IsComplete: true } ? r : null;
    }

    /// <summary>
    /// The registration was cancelled with the BIR and no new one is complete yet: the counter must not sell. (A counter that
    /// never printed registered documents is not affected; it prints the "not yet registered" layout.)
    /// </summary>
    internal async Task<bool> IsStoppedAsync(Guid deviceId, CancellationToken ct)
    {
        if (await registrations.GetCurrentAsync(deviceId, clock.UtcNow, ct) is null or { IsComplete: true })
        {
            return false;
        }

        return (await registrations.ListAsync(deviceId, ct)).Any(r => r.IsCancelled);
    }

    /// <summary>Whether the counter recorded documents while a complete registration was in force, since the last cancellation.</summary>
    internal async Task<bool> IssuedRegisteredAsync(Guid deviceId, CancellationToken ct)
    {
        var rows = (await registrations.ListAsync(deviceId, ct)).ToList();
        for (var i = rows.FindLastIndex(r => r.Cleared) + 1; i < rows.Count; i++)
        {
            if (rows[i].IsComplete && await totals.AnyAsync(deviceId, rows[i].EffectiveFrom, i + 1 < rows.Count ? rows[i + 1].EffectiveFrom : null, ct))
            {
                return true;
            }
        }

        return false;
    }

    public Task<ComplianceSettings> SettingsAsync(Guid tenantId, CancellationToken ct = default) => settings.GetAsync(tenantId, ct);

    internal Task<string> ProtectAsync(string value, CancellationToken ct) => protector.ProtectAsync(value, ct);

    internal async Task<string?> UnprotectOrNullAsync(string? value, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(value) ? null : await protector.UnprotectAsync(value, ct);

    internal Task<string> LookupAsync(string typeCode, string normalizedId, CancellationToken ct) =>
        protector.LookupAsync("beneficiary-id", typeCode.ToUpperInvariant() + ":" + normalizedId, ct);

    internal static string NormalizeTin(string? tin, string name)
    {
        try
        {
            return TerminalRegistration.TinText(tin, name) ?? string.Empty;
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
