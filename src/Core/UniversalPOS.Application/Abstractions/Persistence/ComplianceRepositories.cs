using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface ITerminalRegistrationRepository
{
    /// <summary>The newest row in force at <paramref name="at"/> for the device (a cleared row counts and means "none").</summary>
    Task<TerminalRegistration?> GetCurrentAsync(Guid deviceId, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>Every row of the device, oldest first.</summary>
    Task<IReadOnlyList<TerminalRegistration>> ListAsync(Guid deviceId, CancellationToken cancellationToken = default);

    void Add(TerminalRegistration registration);
}

/// <summary>Handwritten invoices that replaced a printed one (append-only).</summary>
public interface IManualInvoiceRepository
{
    Task<IReadOnlyList<ManualInvoice>> ListForSalesAsync(IReadOnlyCollection<Guid> saleIds, CancellationToken cancellationToken = default);

    /// <summary>Recorded on the device in a period, oldest first.</summary>
    Task<IReadOnlyList<ManualInvoice>> ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    Task<bool> NumberUsedAsync(Guid tenantId, string manualNumber, CancellationToken cancellationToken = default);

    void Add(ManualInvoice invoice);
}

public interface IDocumentSeriesRepository
{
    /// <summary>Tracked; the next number is saved with the document in the same transaction.</summary>
    Task<DocumentSeries?> GetAsync(Guid deviceId, SeriesType type, CancellationToken cancellationToken = default);

    void Add(DocumentSeries series);

    Task<IReadOnlyList<DocumentSeries>> ListAsync(Guid deviceId, CancellationToken cancellationToken = default);
}

public interface ITerminalTotalsRepository
{
    /// <summary>Whether the device recorded any sale, void or return in the period (<paramref name="toUtc"/> null = until now).</summary>
    Task<bool> AnyAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken = default);

    /// <summary>Tracked projection of the device's totals.</summary>
    Task<TerminalTotalBalance?> GetBalanceAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>Sum of all entries' net sales: must equal the balance's grand total.</summary>
    Task<decimal> SumNetSalesAsync(Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>The device's entries after <paramref name="afterSequence"/>, in sequence order (what the next Z-reading covers).</summary>
    Task<IReadOnlyList<TerminalTotalEntry>> ListEntriesAsync(Guid deviceId, long afterSequence, CancellationToken cancellationToken = default);

    void Add(TerminalTotalBalance balance);

    void Add(TerminalTotalEntry entry);
}

/// <summary>Special-discount and BIR settings as versioned rows of <c>business_settings</c> (key "discounts").</summary>
public interface IComplianceSettingsRepository
{
    Task<ComplianceSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(Guid tenantId, ComplianceSettings settings, Guid? changedBy, CancellationToken cancellationToken = default);
}

public interface IDiscountBeneficiaryRepository
{
    Task<DiscountBeneficiary?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Tracked; by type and the ID's keyed hash.</summary>
    Task<DiscountBeneficiary?> FindAsync(Guid tenantId, string typeCode, string idLookup, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiscountBeneficiary>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    void Add(DiscountBeneficiary beneficiary);
}

/// <summary>One issued document for the e-journal.</summary>
/// <param name="DocumentType">SALE, VOID, RETURN, REPRINT, PAYMENT…</param>
/// <param name="Text">The document exactly as issued, one printed line per text line.</param>
public sealed record EJournalInput(Guid TenantId, Guid BranchId, Guid DeviceId, Guid? UserId, string DocumentType, Guid DocumentId,
    string DocumentNumber, string Text);

public sealed record EJournalItem(long Sequence, DateTimeOffset OccurredAt, string DocumentType, Guid DocumentId, string DocumentNumber,
    Guid? UserId, string Text, string Hash);

public sealed record EJournalQuery(Guid DeviceId, DateTimeOffset FromUtc, DateTimeOffset ToUtc, string? DocumentType, string? NumberContains, int Take);

/// <param name="FirstBrokenSequence">The first entry whose hash or link does not match, if any.</param>
public sealed record EJournalVerification(bool IsValid, long EntriesChecked, long? FirstBrokenSequence, string? Reason);

/// <summary>
/// Append-only, hash-chained journal of every issued document, per terminal. Entries are staged in the current unit of
/// work, so a document and its journal entry are saved together.
/// </summary>
public interface IEJournal
{
    Task AppendAsync(EJournalInput entry, CancellationToken cancellationToken = default);

    /// <summary>Oldest first.</summary>
    Task<IReadOnlyList<EJournalItem>> ListAsync(EJournalQuery query, CancellationToken cancellationToken = default);

    Task<EJournalVerification> VerifyAsync(Guid deviceId, CancellationToken cancellationToken = default);
}
