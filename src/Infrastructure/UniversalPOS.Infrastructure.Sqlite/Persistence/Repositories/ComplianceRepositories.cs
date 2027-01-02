using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class TerminalRegistrationRepository(LocalDbContext db) : ITerminalRegistrationRepository
{
    public async Task<TerminalRegistration?> GetCurrentAsync(Guid deviceId, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var rows = await db.TerminalRegistrations.AsNoTracking().Where(r => r.DeviceId == deviceId && r.EffectiveFrom <= at)
            .ToListAsync(cancellationToken);
        return rows.OrderByDescending(r => r.EffectiveFrom).ThenByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefault();
    }

    public async Task<IReadOnlyList<TerminalRegistration>> ListAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var rows = await db.TerminalRegistrations.AsNoTracking().Where(r => r.DeviceId == deviceId).ToListAsync(cancellationToken);
        return rows.OrderBy(r => r.EffectiveFrom).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).ToList();
    }

    public void Add(TerminalRegistration registration) => db.TerminalRegistrations.Add(registration);
}

internal sealed class ManualInvoiceRepository(LocalDbContext db) : IManualInvoiceRepository
{
    public async Task<IReadOnlyList<ManualInvoice>> ListForSalesAsync(IReadOnlyCollection<Guid> saleIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(saleIds);
        var result = new List<ManualInvoice>();
        foreach (var chunk in saleIds.Chunk(500))
        {
            result.AddRange(await db.ManualInvoices.AsNoTracking().Where(m => chunk.Contains(m.SaleId)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public async Task<IReadOnlyList<ManualInvoice>> ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.ManualInvoices.AsNoTracking().Where(m => m.DeviceId == deviceId && m.OccurredAt >= fromUtc && m.OccurredAt < toUtc)
            .OrderBy(m => m.OccurredAt).ToListAsync(cancellationToken);

    public Task<bool> NumberUsedAsync(Guid tenantId, string manualNumber, CancellationToken cancellationToken = default) =>
        db.ManualInvoices.AnyAsync(m => m.TenantId == tenantId && m.ManualNumber == manualNumber, cancellationToken);

    public void Add(ManualInvoice invoice) => db.ManualInvoices.Add(invoice);
}

internal sealed class DocumentSeriesRepository(LocalDbContext db) : IDocumentSeriesRepository
{
    public async Task<DocumentSeries?> GetAsync(Guid deviceId, SeriesType type, CancellationToken cancellationToken = default) =>
        db.DocumentSeries.Local.FirstOrDefault(s => s.DeviceId == deviceId && s.Type == type)
        ?? await db.DocumentSeries.FirstOrDefaultAsync(s => s.DeviceId == deviceId && s.Type == type, cancellationToken);

    public void Add(DocumentSeries series) => db.DocumentSeries.Add(series);

    public async Task<IReadOnlyList<DocumentSeries>> ListAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var saved = await db.DocumentSeries.Where(s => s.DeviceId == deviceId).ToListAsync(cancellationToken);
        return [.. saved, .. db.DocumentSeries.Local.Where(s => s.DeviceId == deviceId && saved.All(x => x.Id != s.Id))];
    }
}

internal sealed class TerminalTotalsRepository(LocalDbContext db) : ITerminalTotalsRepository
{
    public async Task<TerminalTotalBalance?> GetBalanceAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        db.TerminalTotalBalances.Local.FirstOrDefault(b => b.DeviceId == deviceId)
        ?? await db.TerminalTotalBalances.FirstOrDefaultAsync(b => b.DeviceId == deviceId, cancellationToken);

    public Task<bool> AnyAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken = default) =>
        db.TerminalTotals.AnyAsync(e => e.DeviceId == deviceId && e.OccurredAt >= fromUtc && (toUtc == null || e.OccurredAt < toUtc), cancellationToken);

    public async Task<decimal> SumNetSalesAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var values = await db.TerminalTotals.AsNoTracking().Where(e => e.DeviceId == deviceId).Select(e => e.NetSales).ToListAsync(cancellationToken);
        return values.Sum(v => v.Amount);
    }

    public async Task<IReadOnlyList<TerminalTotalEntry>> ListEntriesAsync(Guid deviceId, long afterSequence, CancellationToken cancellationToken = default) =>
        await db.TerminalTotals.AsNoTracking().Where(e => e.DeviceId == deviceId && e.Sequence > afterSequence).OrderBy(e => e.Sequence)
            .ToListAsync(cancellationToken);

    public void Add(TerminalTotalBalance balance) => db.TerminalTotalBalances.Add(balance);

    public void Add(TerminalTotalEntry entry) => db.TerminalTotals.Add(entry);
}

internal sealed class DiscountBeneficiaryRepository(LocalDbContext db) : IDiscountBeneficiaryRepository
{
    public async Task<DiscountBeneficiary?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.DiscountBeneficiaries.Local.FirstOrDefault(b => b.Id == id)
        ?? await db.DiscountBeneficiaries.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);

    public async Task<DiscountBeneficiary?> FindAsync(Guid tenantId, string typeCode, string idLookup, CancellationToken cancellationToken = default) =>
        db.DiscountBeneficiaries.Local.FirstOrDefault(b => b.TenantId == tenantId && b.TypeCode == typeCode && b.IdLookup == idLookup)
        ?? await db.DiscountBeneficiaries.FirstOrDefaultAsync(b => b.TenantId == tenantId && b.TypeCode == typeCode && b.IdLookup == idLookup,
            cancellationToken);

    public async Task<IReadOnlyList<DiscountBeneficiary>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new List<DiscountBeneficiary>();
        foreach (var chunk in ids.Distinct().Chunk(500))
        {
            result.AddRange(await db.DiscountBeneficiaries.AsNoTracking().Where(b => chunk.Contains(b.Id)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public void Add(DiscountBeneficiary beneficiary) => db.DiscountBeneficiaries.Add(beneficiary);
}

/// <summary>Special-discount and BIR settings as versioned rows of <c>business_settings</c> (key "discounts").</summary>
internal sealed class ComplianceSettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : IComplianceSettingsRepository
{
    internal const string Key = "discounts";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ComplianceSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == Key).ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? ComplianceSettings.Default
            : JsonSerializer.Deserialize<ComplianceSettings>(current.Value, Json) ?? throw new InvalidOperationException("Corrupt discount settings.");
    }

    public async Task SaveAsync(Guid tenantId, ComplianceSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var saved = await db.BusinessSettings.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Key == Key)
            .Select(s => (int?)s.Version)
            .MaxAsync(cancellationToken) ?? 0;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).Select(s => s.Version).DefaultIfEmpty(0).Max();
        var now = clock.UtcNow;
        db.BusinessSettings.Add(new BusinessSettingRecord
        {
            Id = ids.NewId(),
            TenantId = tenantId,
            Key = Key,
            Value = JsonSerializer.Serialize(settings, Json),
            Version = Math.Max(saved, staged) + 1,
            EffectiveFrom = now,
            CreatedAt = now,
            CreatedBy = changedBy,
        });
    }
}
