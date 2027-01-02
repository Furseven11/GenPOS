using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Tests;

/// <summary>Compliance repositories of the fake store (series, totals, registration, beneficiaries, settings, e-journal).</summary>
internal sealed partial class FakeStore : ITerminalRegistrationRepository, IDocumentSeriesRepository, ITerminalTotalsRepository,
    IDiscountBeneficiaryRepository, IManualInvoiceRepository, IComplianceSettingsRepository, IEJournal, IFieldProtector
{
    private readonly List<DiscountBeneficiary> _pendingBeneficiaries = [];
    private readonly List<DocumentSeries> _pendingSeries = [];
    private readonly List<TerminalTotalBalance> _pendingBalances = [];

    public List<TerminalRegistration> Registrations { get; } = [];
    public List<DocumentSeries> Series { get; } = [];
    public List<TerminalTotalBalance> TotalBalances { get; } = [];
    public List<TerminalTotalEntry> TotalEntries { get; } = [];
    public List<DiscountBeneficiary> Beneficiaries { get; } = [];
    public List<(Guid TenantId, ComplianceSettings Settings)> ComplianceSettingVersions { get; } = [];
    public List<EJournalItem> Journal { get; } = [];

    partial void ClearCompliancePending()
    {
        _pendingBeneficiaries.Clear();
        _pendingSeries.Clear();
        _pendingBalances.Clear();
    }

    public Task<TerminalRegistration?> GetCurrentAsync(Guid deviceId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
        Task.FromResult(Registrations.Where(r => r.DeviceId == deviceId && r.EffectiveFrom <= at).OrderBy(r => r.EffectiveFrom)
            .LastOrDefault());

    Task<IReadOnlyList<TerminalRegistration>> ITerminalRegistrationRepository.ListAsync(Guid deviceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TerminalRegistration>>(Registrations.Where(r => r.DeviceId == deviceId).OrderBy(r => r.EffectiveFrom).ToList());

    public List<ManualInvoice> ManualInvoices { get; } = [];

    public Task<IReadOnlyList<ManualInvoice>> ListForSalesAsync(IReadOnlyCollection<Guid> saleIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ManualInvoice>>(ManualInvoices.Where(m => saleIds.Contains(m.SaleId)).ToList());

    Task<IReadOnlyList<ManualInvoice>> IManualInvoiceRepository.ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ManualInvoice>>(ManualInvoices.Where(m => m.DeviceId == deviceId && m.OccurredAt >= fromUtc && m.OccurredAt < toUtc)
            .OrderBy(m => m.OccurredAt).ToList());

    public Task<bool> NumberUsedAsync(Guid tenantId, string manualNumber, CancellationToken cancellationToken = default) =>
        Task.FromResult(ManualInvoices.Any(m => m.TenantId == tenantId && m.ManualNumber == manualNumber));

    public void Add(ManualInvoice invoice) => Stage(() => ManualInvoices.Add(invoice));

    public Task<bool> AnyAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(TotalEntries.Any(e => e.DeviceId == deviceId && e.OccurredAt >= fromUtc && (toUtc is null || e.OccurredAt < toUtc)));

    public void Add(TerminalRegistration registration) => Stage(() => Registrations.Add(registration));

    public Task<DocumentSeries?> GetAsync(Guid deviceId, SeriesType type, CancellationToken cancellationToken = default) =>
        Task.FromResult(Series.Concat(_pendingSeries).FirstOrDefault(s => s.DeviceId == deviceId && s.Type == type));

    Task<IReadOnlyList<DocumentSeries>> IDocumentSeriesRepository.ListAsync(Guid deviceId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DocumentSeries>>(Series.Concat(_pendingSeries).Where(s => s.DeviceId == deviceId).Distinct().ToList());

    public void Add(DocumentSeries series)
    {
        _pendingSeries.Add(series);
        Stage(() => Series.Add(series));
    }

    public Task<TerminalTotalBalance?> GetBalanceAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(TotalBalances.Concat(_pendingBalances).FirstOrDefault(b => b.DeviceId == deviceId));

    public Task<decimal> SumNetSalesAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(TotalEntries.Where(e => e.DeviceId == deviceId).Sum(e => e.NetSales.Amount));

    public void Add(TerminalTotalBalance balance)
    {
        _pendingBalances.Add(balance);
        Stage(() => TotalBalances.Add(balance));
    }

    public void Add(TerminalTotalEntry entry) => Stage(() => TotalEntries.Add(entry));

    public Task<IReadOnlyList<TerminalTotalEntry>> ListEntriesAsync(Guid deviceId, long afterSequence, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TerminalTotalEntry>>(TotalEntries.Where(e => e.DeviceId == deviceId && e.Sequence > afterSequence)
            .OrderBy(e => e.Sequence).ToList());

    Task<DiscountBeneficiary?> IDiscountBeneficiaryRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Beneficiaries.Concat(_pendingBeneficiaries).FirstOrDefault(b => b.Id == id));

    public Task<DiscountBeneficiary?> FindAsync(Guid tenantId, string typeCode, string idLookup, CancellationToken cancellationToken = default) =>
        Task.FromResult(Beneficiaries.Concat(_pendingBeneficiaries)
            .FirstOrDefault(b => b.TenantId == tenantId && b.TypeCode == typeCode && b.IdLookup == idLookup));

    Task<IReadOnlyList<DiscountBeneficiary>> IDiscountBeneficiaryRepository.ListByIdsAsync(IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscountBeneficiary>>(Beneficiaries.Where(b => ids.Contains(b.Id)).ToList());

    public void Add(DiscountBeneficiary beneficiary)
    {
        _pendingBeneficiaries.Add(beneficiary);
        Stage(() => Beneficiaries.Add(beneficiary));
    }

    Task<ComplianceSettings> IComplianceSettingsRepository.GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(ComplianceSettingVersions.LastOrDefault(s => s.TenantId == tenantId).Settings ?? ComplianceSettings.Default);

    Task IComplianceSettingsRepository.SaveAsync(Guid tenantId, ComplianceSettings settings, Guid? changedBy, CancellationToken cancellationToken)
    {
        Stage(() => ComplianceSettingVersions.Add((tenantId, settings)));
        return Task.CompletedTask;
    }

    public Task AppendAsync(EJournalInput entry, CancellationToken cancellationToken = default)
    {
        Stage(() => Journal.Add(new EJournalItem(Journal.Count + 1, DateTimeOffset.UnixEpoch, entry.DocumentType, entry.DocumentId,
            entry.DocumentNumber, entry.UserId, entry.Text, "hash")));
        return Task.CompletedTask;
    }

    Task<IReadOnlyList<EJournalItem>> IEJournal.ListAsync(EJournalQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EJournalItem>>(Journal.Where(j => query.DocumentType == null || j.DocumentType == query.DocumentType)
            .Take(query.Take).ToList());

    public Task<EJournalVerification> VerifyAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new EJournalVerification(true, Journal.Count, null, null));

    // Reversible stand-in for AES-GCM (the real protector is tested in the SQLite tests).
    public Task<string> ProtectAsync(string plainText, CancellationToken cancellationToken = default) =>
        Task.FromResult("enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText)));

    public Task<string> UnprotectAsync(string protectedText, CancellationToken cancellationToken = default) =>
        Task.FromResult(Encoding.UTF8.GetString(Convert.FromBase64String(protectedText[4..])));

    public Task<string> LookupAsync(string purpose, string value, CancellationToken cancellationToken = default) =>
        Task.FromResult(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(purpose + value))));
}
