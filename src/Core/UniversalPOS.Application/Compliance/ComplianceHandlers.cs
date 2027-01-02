using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Compliance;

public static class ComplianceEvents
{
    public const string RegistrationSaved = "compliance.registration.saved";
    public const string SettingsUpdated = "compliance.settings.updated";
    public const string ManualInvoiceRecorded = "compliance.manual_invoice.recorded";
}

/// <param name="Protected">Registered documents were printed: the details must stay complete, and clearing needs the BIR's cancellation.</param>
/// <param name="Stopped">The registration was cancelled and no new one is complete: the counter can't sell.</param>
/// <param name="Notice">Something to look at, e.g. an accreditation about to expire.</param>
/// <param name="Missing">Fields still empty; the registered layout is used only when none are missing.</param>
public sealed record BirRegistrationView(TerminalRegistrationDetails? Details, bool IsComplete, DateTimeOffset? EffectiveFrom,
    IReadOnlyList<string> Missing, Guid DeviceId, bool Protected = false, bool Stopped = false, string? Notice = null);

public sealed record SaveBirRegistrationCommand(TerminalRegistrationDetails Details, Guid? ApprovalId = null);

public sealed record SaveComplianceSettingsCommand(ComplianceSettings Settings, Guid? ApprovalId = null);

/// <summary>The terminal's BIR registration screen (Sprint 06). Saving needs bir.settings (or a manager's approval).</summary>
public sealed class BirRegistrationHandler(
    IAuthorizationService authorization,
    ITerminalRegistrationRepository registrations,
    ComplianceService compliance,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<BirRegistrationView> GetAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        var current = await registrations.GetCurrentAsync(actor.DeviceId, clock.UtcNow, cancellationToken);
        if (current is null || current.Cleared)
        {
            return new BirRegistrationView(null, false, current?.EffectiveFrom, Missing(null), actor.DeviceId,
                Stopped: await compliance.IsStoppedAsync(actor.DeviceId, cancellationToken));
        }

        return new BirRegistrationView(current.Details, current.IsComplete, current.EffectiveFrom, Missing(current), actor.DeviceId,
            await compliance.IssuedRegisteredAsync(actor.DeviceId, cancellationToken), await compliance.IsStoppedAsync(actor.DeviceId, cancellationToken),
            Notice(current));
    }

    public async Task<BirRegistrationView> SaveAsync(SaveBirRegistrationCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.BirSettings, command.ApprovalId, cancellationToken);
        var now = clock.UtcNow;
        var registration = Rule(() => new TerminalRegistration(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, command.Details, now, now,
            actor.UserId));
        await EnsureAllowedAsync(registration, cancellationToken);
        await WriteAsync(actor, registration, "bir.registration_saved", cancellationToken);
        return await GetAsync(cancellationToken);
    }

    /// <summary>A registration that turns the registered layout on must be exact; one that was used must stay complete.</summary>
    private async Task EnsureAllowedAsync(TerminalRegistration r, CancellationToken ct)
    {
        if (!r.IsComplete)
        {
            if (await compliance.IssuedRegisteredAsync(r.DeviceId, ct))
            {
                throw new ValidationException("This counter already printed registered documents, so its BIR details must stay complete. Missing: "
                                              + string.Join(", ", Missing(r)) + ".");
            }

            return;
        }

        var missing = TerminalRegistration.StrictlyMissing(r.Details);
        if (missing.Count > 0)
        {
            throw new ValidationException("Also needed before the registered layout is turned on: " + string.Join(", ", missing) + ".");
        }

        if (r.AccreditationValidUntil < r.AccreditationValidFrom)
        {
            throw new ValidationException("The accreditation's valid-until date is before its date issued.");
        }

        if (r.AccreditationValidUntil < Today)
        {
            throw new ValidationException("The accreditation has expired. Enter the details of the current one.");
        }
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.AddHours(8).DateTime); // Philippine date

    private string? Notice(TerminalRegistration r)
    {
        if (!r.IsComplete)
        {
            return null;
        }

        var wrong = TerminalRegistration.StrictlyMissing(r.Details);
        if (wrong.Count > 0)
        {
            return "Please complete: " + string.Join(", ", wrong) + ".";
        }

        return r.AccreditationValidUntil is { } until && until < Today.AddDays(90)
            ? until < Today
                ? $"The accreditation expired on {until:MMM d, yyyy}. Ask your supplier or the RDO before you sell."
                : $"The accreditation is valid until {until:MMM d, yyyy}."
            : null;
    }

    /// <summary>
    /// Takes the registration off again. Test details that were never used clear freely, back to the unregistered layout. After
    /// registered documents were printed, the BIR's cancellation reference is needed, and the counter stops selling until it is
    /// registered again.
    /// </summary>
    public async Task ClearAsync(Guid? approvalId = null, CancellationToken cancellationToken = default, string? cancellationReference = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.BirSettings, approvalId, cancellationToken);
        var used = await compliance.IssuedRegisteredAsync(actor.DeviceId, cancellationToken);
        if (used && string.IsNullOrWhiteSpace(cancellationReference))
        {
            throw new ValidationException("This counter already printed registered documents. Enter the reference of the BIR's cancellation letter to clear the registration.");
        }

        var now = clock.UtcNow;
        var empty = new TerminalRegistrationDetails("", "", true, "", null, "", "", "", "", null, null, "", null, "", "", null);
        var registration = Rule(() => new TerminalRegistration(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, empty, now, now, actor.UserId,
            cleared: true, used ? cancellationReference : null));
        await WriteAsync(actor, registration, "bir.registration_cleared", cancellationToken);
    }

    private Task WriteAsync(Actor actor, TerminalRegistration r, string action, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async ct =>
        {
            registrations.Add(r);
            await outbox.EnqueueAsync(ComplianceEvents.RegistrationSaved, "terminal_registration", r.Id, new
            {
                r.Id,
                r.TenantId,
                r.BranchId,
                r.DeviceId,
                r.Cleared,
                r.CancelledReference,
                Details = r.Details,
                r.EffectiveFrom,
                r.CreatedBy,
            }, ct);
            await auditLog.AppendAsync(new AuditEntry(action, "terminal_registration", r.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new
                {
                    r.AccreditationNumber,
                    r.PtuNumber,
                    r.Min,
                    r.SerialNumber,
                    r.VatRegistered,
                    r.PercentageTax,
                    r.CancelledReference,
                    complete = r.IsComplete,
                    approvedBy = actor.ApprovedBy,
                })), ct);
        }, cancellationToken);

    private static IReadOnlyList<string> Missing(TerminalRegistration? r)
    {
        if (r is null)
        {
            return ["All details"];
        }

        var missing = new List<string>();
        void Check(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                missing.Add(name);
            }
        }

        Check(r.SellerName, "Registered name");
        Check(r.SellerAddress, "Registered address");
        Check(r.Tin, "TIN");
        Check(r.SupplierName, "Supplier name");
        Check(r.SupplierAddress, "Supplier address");
        Check(r.SupplierTin, "Supplier TIN");
        Check(r.AccreditationNumber, "Accreditation number");
        Check(r.PtuNumber, "PTU number");
        if (r.PtuDate is null)
        {
            missing.Add("PTU date");
        }

        Check(r.Min, "MIN");
        Check(r.SerialNumber, "Serial number");
        return missing;
    }

    private static T Rule<T>(Func<T> change)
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
}

/// <summary>Special-discount rules, buyer-details amount and return window (versioned configuration).</summary>
public sealed class ComplianceSettingsHandler(
    IAuthorizationService authorization,
    IComplianceSettingsRepository settings,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog)
{
    public async Task<ComplianceSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return await settings.GetAsync(actor.TenantId, cancellationToken);
    }

    public async Task SaveAsync(SaveComplianceSettingsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SettingsEdit, command.ApprovalId, cancellationToken);
        try
        {
            command.Settings.Validate();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        var before = await settings.GetAsync(actor.TenantId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SaveAsync(actor.TenantId, command.Settings, actor.UserId, ct);
            await outbox.EnqueueAsync(ComplianceEvents.SettingsUpdated, "compliance_settings", actor.TenantId,
                new { actor.TenantId, Settings = command.Settings }, ct);
            await auditLog.AppendAsync(new AuditEntry("settings.discounts_updated", "compliance_settings", actor.TenantId, actor.TenantId,
                actor.BranchId, actor.DeviceId, actor.UserId, AuditJson.Of(before),
                AuditJson.Of(new { values = command.Settings, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }
}

public sealed record EJournalRow(long Sequence, DateTimeOffset LocalTime, string DocumentType, string DocumentNumber, string Text);

public sealed record TerminalTotalsView(decimal GrandTotal, decimal GrossSales, decimal RegularDiscounts, decimal SpecialDiscounts,
    decimal VatExemptions, decimal VatableSales, decimal Vat, decimal VatExemptSales, decimal ZeroRatedSales, decimal Voids, decimal Returns,
    long SalesCount, long VoidCount, long ReturnCount, string? LastSeriesNumber, bool TotalsMatch);

public enum ExportFormat
{
    Text = 1,
    Csv = 2,
}

public sealed record ExportFile(string FileName, string Content, int Count);

/// <summary>The e-journal viewer and export, terminal totals and the chain check (ejournal.view / ejournal.export).</summary>
public sealed class EJournalHandler(
    IAuthorizationService authorization,
    IEJournal journal,
    ITerminalTotalsRepository totals,
    IDocumentSeriesRepository series,
    IBranchRepository branches,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog)
{
    public const int MaxRows = 5000;
    public const int MaxExportRows = 200_000;

    /// <param name="from">First store-local day.</param>
    /// <param name="to">Last store-local day (inclusive).</param>
    public async Task<IReadOnlyList<EJournalRow>> ListAsync(DateOnly from, DateOnly to, string? documentType = null, string? number = null,
        Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.EJournalView, approvalId, cancellationToken);
        return await RowsAsync(actor, from, to, documentType, number, MaxRows, cancellationToken);
    }

    public async Task<ExportFile> ExportAsync(DateOnly from, DateOnly to, ExportFormat format, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.EJournalExport, approvalId, cancellationToken);
        var rows = await RowsAsync(actor, from, to, null, null, MaxExportRows, cancellationToken);
        var sb = new StringBuilder();
        if (format == ExportFormat.Csv)
        {
            Csv.AppendRecord(sb, ["sequence", "date_time", "document_type", "document_number", "text"]);
            foreach (var r in rows)
            {
                Csv.AppendRecord(sb, [r.Sequence.ToString(CultureInfo.InvariantCulture), Stamp(r.LocalTime), r.DocumentType, r.DocumentNumber,
                    Csv.ProtectText(r.Text)]);
            }
        }
        else
        {
            foreach (var r in rows)
            {
                sb.Append("#").Append(r.Sequence.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(r.DocumentType).Append(' ')
                    .Append(r.DocumentNumber).Append(' ').Append(Stamp(r.LocalTime)).Append("\r\n");
                sb.Append(r.Text.Replace("\n", "\r\n", StringComparison.Ordinal)).Append("\r\n\r\n");
            }
        }

        var name = $"ejournal_{from:yyyyMMdd}-{to:yyyyMMdd}.{(format == ExportFormat.Csv ? "csv" : "txt")}";
        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(new AuditEntry("ejournal.exported", "ejournal", actor.DeviceId, actor.TenantId,
            actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(new { from, to, format = format.ToString(), rows = rows.Count,
                approvedBy = actor.ApprovedBy })), ct), cancellationToken);
        return new ExportFile(name, sb.ToString(), rows.Count);
    }

    public async Task<EJournalVerification> VerifyAsync(Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.EJournalView, approvalId, cancellationToken);
        return await journal.VerifyAsync(actor.DeviceId, cancellationToken);
    }

    public async Task<TerminalTotalsView> TotalsAsync(Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.EJournalView, approvalId, cancellationToken);
        var b = await totals.GetBalanceAsync(actor.DeviceId, cancellationToken);
        var sum = await totals.SumNetSalesAsync(actor.DeviceId, cancellationToken);
        var invoices = await series.GetAsync(actor.DeviceId, SeriesType.Invoice, cancellationToken);
        var last = invoices is null || invoices.LastNumber == 0 ? null : DocumentSeries.Format(invoices.LastNumber);
        if (b is null)
        {
            return new TerminalTotalsView(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, last, sum == 0);
        }

        return new TerminalTotalsView(b.GrandTotal.Amount, b.GrossSales.Amount, b.RegularDiscounts.Amount, b.SpecialDiscounts.Amount,
            b.VatExemptions.Amount, b.VatableSales.Amount, b.Vat.Amount, b.VatExemptSales.Amount, b.ZeroRatedSales.Amount, b.Voids.Amount,
            b.Returns.Amount, b.Invoices, b.VoidCount, b.ReturnCount, last, sum == b.GrandTotal.Amount);
    }

    private async Task<IReadOnlyList<EJournalRow>> RowsAsync(Actor actor, DateOnly from, DateOnly to, string? documentType, string? number, int take,
        CancellationToken ct)
    {
        if (to < from)
        {
            throw new ValidationException("The end date is before the start date.");
        }

        if (to.DayNumber - from.DayNumber > 366)
        {
            throw new ValidationException("Choose at most one year.");
        }

        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);
        var items = await journal.ListAsync(new EJournalQuery(actor.DeviceId, StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To,
            string.IsNullOrWhiteSpace(documentType) ? null : documentType, string.IsNullOrWhiteSpace(number) ? null : number.Trim(), take), ct);
        return items.Select(i => new EJournalRow(i.Sequence, StoreTime.ToLocal(i.OccurredAt, zone), i.DocumentType, i.DocumentNumber, i.Text))
            .ToList();
    }

    private static string Stamp(DateTimeOffset t) => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}

public sealed record DiscountRegisterRow(DateTimeOffset LocalTime, string SeriesNumber, string SaleNumber, string TypeCode, string BeneficiaryName,
    string MaskedId, decimal Gross, decimal Discount, decimal VatExemption, decimal Net);

/// <summary>Special-discount register per type and period (for the tax-deduction claims). IDs are shown masked.</summary>
public sealed class DiscountRegisterHandler(
    IAuthorizationService authorization,
    ISaleRepository sales,
    IDiscountBeneficiaryRepository beneficiaries,
    IBranchRepository branches,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog)
{
    public async Task<IReadOnlyList<DiscountRegisterRow>> ListAsync(DateOnly from, DateOnly to, string? typeCode = null, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.EJournalView, approvalId, cancellationToken);
        return await RowsAsync(actor, from, to, typeCode, cancellationToken);
    }

    public async Task<ExportFile> ExportAsync(DateOnly from, DateOnly to, string? typeCode = null, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.EJournalExport, approvalId, cancellationToken);
        var rows = await RowsAsync(actor, from, to, typeCode, cancellationToken);
        var sb = new StringBuilder();
        Csv.AppendRecord(sb, ["date_time", "invoice_number", "sale_number", "type", "beneficiary", "id", "gross", "discount", "vat_exemption", "net"]);
        foreach (var r in rows)
        {
            Csv.AppendRecord(sb, [r.LocalTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), r.SeriesNumber, r.SaleNumber, r.TypeCode,
                Csv.ProtectText(r.BeneficiaryName), r.MaskedId, Num(r.Gross), Num(r.Discount), Num(r.VatExemption), Num(r.Net)]);
        }

        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(new AuditEntry("discount_register.exported", "discount_register", actor.DeviceId,
            actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(new { from, to, typeCode, rows = rows.Count,
                approvedBy = actor.ApprovedBy })), ct), cancellationToken);
        return new ExportFile($"special_discounts_{from:yyyyMMdd}-{to:yyyyMMdd}.csv", sb.ToString(), rows.Count);
    }

    private async Task<IReadOnlyList<DiscountRegisterRow>> RowsAsync(Actor actor, DateOnly from, DateOnly to, string? typeCode, CancellationToken ct)
    {
        if (to < from || to.DayNumber - from.DayNumber > 366)
        {
            throw new ValidationException("Choose a period of at most one year.");
        }

        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);
        var list = await sales.ListSpecialAsync(actor.BranchId, StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To,
            string.IsNullOrWhiteSpace(typeCode) ? null : typeCode.Trim().ToUpperInvariant(), ct);
        var ids = list.Where(s => s.BeneficiaryId is not null).Select(s => s.BeneficiaryId!.Value)
            .Concat(list.SelectMany(s => s.Beneficiaries.Select(b => b.BeneficiaryId))).Distinct().ToList();
        var people = (await beneficiaries.ListByIdsAsync(ids, ct)).ToDictionary(b => b.Id);
        var rows = new List<DiscountRegisterRow>();
        foreach (var s in list)
        {
            var local = StoreTime.ToLocal(s.OccurredAt, zone);
            if (s.Beneficiaries.Count > 0)
            {
                // A group bill (Sprint 08e Step 3): one row per beneficiary with their part of the discount.
                rows.AddRange(s.Beneficiaries.Select(b => new DiscountRegisterRow(local, s.InvoiceNumber ?? "-", s.Number, s.SpecialDiscountType ?? "-",
                    b.Name, people.GetValueOrDefault(b.BeneficiaryId)?.MaskedId ?? "-", b.Gross.Amount, b.SpecialDiscount.Amount, b.VatExemption.Amount,
                    b.Net.Amount)));
                continue;
            }

            var special = s.Lines.Where(l => l.SpecialKind is not null).ToList();
            var person = s.BeneficiaryId is { } id ? people.GetValueOrDefault(id) : null;
            rows.Add(new DiscountRegisterRow(local, s.InvoiceNumber ?? "-", s.Number, s.SpecialDiscountType ?? "-",
                s.BeneficiaryName ?? person?.Name ?? "-", person?.MaskedId ?? "-", special.Sum(l => l.Gross.Amount), s.SpecialDiscounts.Amount,
                s.VatExemptions.Amount, special.Sum(l => l.Net.Amount)));
        }

        return rows;
    }

    private static string Num(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
}
