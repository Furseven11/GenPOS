using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class SerialRepository(LocalDbContext db) : ISerialRepository
{
    public async Task<SerialUnit?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.SerialUnits.Local.FindEntry(id)?.Entity ?? await db.SerialUnits.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

    public async Task<IReadOnlyList<SerialUnit>> FindAsync(Guid branchId, string serial, CancellationToken cancellationToken = default) =>
        await db.SerialUnits.AsNoTracking().Where(u => u.BranchId == branchId && (u.Serial == serial || u.Serial2 == serial)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SerialUnit>> ListAsync(SerialQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.SerialUnits.AsNoTracking().Where(u => u.BranchId == query.BranchId);
        if (query.State is { } state)
        {
            q = q.Where(u => u.State == state);
        }

        if (query.ProductId is { } product)
        {
            q = q.Where(u => u.ProductId == product);
        }

        if (query.ToCheck)
        {
            q = q.Where(u => u.NeedsCheck || u.SoldTwice);
        }

        if (LikeText.Contains(query.Text) is { } like)
        {
            q = q.Where(u => EF.Functions.Like(u.Serial, like, "\\") || (u.Serial2 != null && EF.Functions.Like(u.Serial2, like, "\\"))
                || EF.Functions.Like(u.ProductName, like, "\\") || EF.Functions.Like(u.Sku, like, "\\")
                || (u.SaleNumber != null && EF.Functions.Like(u.SaleNumber, like, "\\"))
                || (u.CustomerName != null && EF.Functions.Like(u.CustomerName, like, "\\")));
        }

        return await q.OrderByDescending(u => u.UpdatedAt).ThenBy(u => u.Serial).Take(query.Take).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SerialUnit>> ListBySaleAsync(Guid branchId, Guid saleId, CancellationToken cancellationToken = default) =>
        await db.SerialUnits.AsNoTracking().Where(u => u.BranchId == branchId && u.SaleId == saleId).OrderBy(u => u.Serial).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, int>> CountInStockAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        await db.SerialUnits.AsNoTracking().IgnoreAutoIncludes()
            .Where(u => u.BranchId == branchId && (u.State == SerialState.InStock || u.State == SerialState.SetAside))
            .GroupBy(u => u.ProductId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

    public void Add(SerialUnit unit) => db.SerialUnits.Add(unit);
}

internal sealed class GadgetRepository(LocalDbContext db) : IGadgetRepository
{
    public async Task<Quotation?> GetQuotationAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Quotations.Local.FindEntry(id)?.Entity ?? await db.Quotations.FirstOrDefaultAsync(q => q.Id == id, cancellationToken);

    public Task<Quotation?> GetQuotationBySaleAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        db.Quotations.FirstOrDefaultAsync(q => q.SaleId == saleId, cancellationToken);

    public async Task<IReadOnlyList<Quotation>> ListQuotationsAsync(Guid tenantId, Guid branchId, bool packages, string? text, bool openOnly, int take,
        CancellationToken cancellationToken = default)
    {
        var q = db.Quotations.AsNoTracking().Where(x => x.TenantId == tenantId && x.IsPackage == packages && (packages || x.BranchId == branchId));
        if (openOnly)
        {
            q = q.Where(x => x.Status == QuotationStatus.Open);
        }

        if (LikeText.Contains(text) is { } like)
        {
            q = q.Where(x => EF.Functions.Like(x.Number, like, "\\") || EF.Functions.Like(x.Title, like, "\\")
                || (x.CustomerName != null && EF.Functions.Like(x.CustomerName, like, "\\")) || (x.Phone != null && EF.Functions.Like(x.Phone, like, "\\")));
        }

        return await q.OrderByDescending(x => x.UpdatedAt).ThenByDescending(x => x.Id).Take(take).ToListAsync(cancellationToken);
    }

    public void Add(Quotation quotation) => db.Quotations.Add(quotation);

    public async Task<JobOrder?> GetJobAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.JobOrders.Local.FindEntry(id)?.Entity ?? await db.JobOrders.FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

    public Task<JobOrder?> GetJobByBillAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        db.JobOrders.FirstOrDefaultAsync(j => j.BillId == saleId, cancellationToken);

    public async Task<IReadOnlyList<JobOrder>> ListJobsAsync(Guid branchId, string? text, bool openOnly, int take, CancellationToken cancellationToken = default)
    {
        var q = db.JobOrders.AsNoTracking().Where(x => x.BranchId == branchId);
        if (openOnly)
        {
            q = q.Where(x => (x.Status != JobStatus.Released && x.Status != JobStatus.Cancelled) || x.UnitOpen);
        }

        if (LikeText.Contains(text) is { } like)
        {
            q = q.Where(x => EF.Functions.Like(x.Number, like, "\\") || EF.Functions.Like(x.CustomerName, like, "\\") || EF.Functions.Like(x.ItemName, like, "\\")
                || (x.Phone != null && EF.Functions.Like(x.Phone, like, "\\")) || (x.Serial != null && EF.Functions.Like(x.Serial, like, "\\"))
                || (x.SaleNumber != null && EF.Functions.Like(x.SaleNumber, like, "\\")));
        }

        return await q.OrderByDescending(x => x.OpenedAt).ThenByDescending(x => x.Id).Take(take).ToListAsync(cancellationToken);
    }

    public void Add(JobOrder job) => db.JobOrders.Add(job);

    public async Task<Reservation?> GetReservationAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Reservations.Local.FindEntry(id)?.Entity ?? await db.Reservations.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

    public Task<Reservation?> GetReservationBySaleAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        db.Reservations.FirstOrDefaultAsync(r => r.SaleId == saleId, cancellationToken);

    public async Task<IReadOnlyList<Reservation>> ListReservationsAsync(Guid branchId, string? text, bool openOnly, int take,
        CancellationToken cancellationToken = default)
    {
        var q = db.Reservations.AsNoTracking().Where(x => x.BranchId == branchId);
        if (openOnly)
        {
            q = q.Where(x => x.Status == ReservationStatus.Open);
        }

        if (LikeText.Contains(text) is { } like)
        {
            q = q.Where(x => EF.Functions.Like(x.Number, like, "\\") || EF.Functions.Like(x.CustomerName, like, "\\")
                || (x.Phone != null && EF.Functions.Like(x.Phone, like, "\\")));
        }

        return await q.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(take).ToListAsync(cancellationToken);
    }

    public void Add(Reservation reservation) => db.Reservations.Add(reservation);

    public async Task<Installment?> GetInstallmentAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Installments.Local.FindEntry(id)?.Entity ?? await db.Installments.FirstOrDefaultAsync(i => i.Id == id, cancellationToken);

    public Task<Installment?> GetInstallmentBySaleAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        db.Installments.FirstOrDefaultAsync(i => i.SaleId == saleId, cancellationToken);

    public async Task<IReadOnlyList<Installment>> ListInstallmentsAsync(Guid branchId, bool owedOnly, int take, CancellationToken cancellationToken = default)
    {
        var q = db.Installments.AsNoTracking().Where(x => x.BranchId == branchId);
        if (owedOnly)
        {
            q = q.Where(x => x.Balance != Money.Zero);
        }

        return await q.OrderBy(x => x.SoldAt).ThenBy(x => x.Id).Take(take).ToListAsync(cancellationToken);
    }

    public void Add(Installment installment) => db.Installments.Add(installment);
}

internal static class LikeText
{
    /// <summary>A LIKE pattern for "contains", with the user's own % and _ taken literally; null when there is nothing to search.</summary>
    public static string? Contains(string? text) => string.IsNullOrWhiteSpace(text) ? null
        : "%" + text.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
