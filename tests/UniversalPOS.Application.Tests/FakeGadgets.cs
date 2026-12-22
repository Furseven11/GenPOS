using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Tests;

/// <summary>Computers and gadgets (Sprint 14).</summary>
internal sealed partial class FakeStore : ISerialRepository, IGadgetRepository
{
    private readonly List<SerialUnit> _pendingSerials = [];

    public List<SerialUnit> Serials { get; } = [];
    public List<Quotation> Quotations { get; } = [];
    public List<JobOrder> Jobs { get; } = [];
    public List<Reservation> Reservations { get; } = [];
    public List<Installment> Installments { get; } = [];

    partial void ClearGadgetsPending() => _pendingSerials.Clear();

    Task<SerialUnit?> ISerialRepository.GetAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Serials.Concat(_pendingSerials).FirstOrDefault(u => u.Id == id));

    Task<IReadOnlyList<SerialUnit>> ISerialRepository.FindAsync(Guid branchId, string serial, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SerialUnit>>(Serials.Where(u => u.BranchId == branchId && (u.Serial == serial || u.Serial2 == serial)).ToList());

    Task<IReadOnlyList<SerialUnit>> ISerialRepository.ListAsync(SerialQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SerialUnit>>(Serials.Where(u => u.BranchId == query.BranchId)
            .Where(u => query.State is null || u.State == query.State)
            .Where(u => query.ProductId is null || u.ProductId == query.ProductId)
            .Where(u => !query.ToCheck || u.NeedsCheck || u.SoldTwice)
            .Where(u => query.Text is null || $"{u.Serial}|{u.Serial2}|{u.ProductName}|{u.Sku}|{u.SaleNumber}|{u.CustomerName}"
                .Contains(query.Text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(u => u.UpdatedAt).Take(query.Take).ToList());

    Task<IReadOnlyList<SerialUnit>> ISerialRepository.ListBySaleAsync(Guid branchId, Guid saleId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SerialUnit>>(Serials.Where(u => u.BranchId == branchId && u.SaleId == saleId).ToList());

    Task<IReadOnlyDictionary<Guid, int>> ISerialRepository.CountInStockAsync(Guid branchId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, int>>(Serials.Where(u => u.BranchId == branchId && u.CanBeSold).GroupBy(u => u.ProductId)
            .ToDictionary(g => g.Key, g => g.Count()));

    void ISerialRepository.Add(SerialUnit unit)
    {
        _pendingSerials.Add(unit);
        Stage(() => Serials.Add(unit));
    }

    Task<Quotation?> IGadgetRepository.GetQuotationAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Quotations.FirstOrDefault(q => q.Id == id));

    Task<Quotation?> IGadgetRepository.GetQuotationBySaleAsync(Guid saleId, CancellationToken cancellationToken) =>
        Task.FromResult(Quotations.FirstOrDefault(q => q.SaleId == saleId));

    Task<IReadOnlyList<Quotation>> IGadgetRepository.ListQuotationsAsync(Guid tenantId, Guid branchId, bool packages, string? text, bool openOnly, int take,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Quotation>>(Quotations.Where(q => q.IsPackage == packages && (!openOnly || q.Status == QuotationStatus.Open)).Take(take).ToList());

    void IGadgetRepository.Add(Quotation quotation) => Stage(() => Quotations.Add(quotation));

    Task<JobOrder?> IGadgetRepository.GetJobAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Jobs.FirstOrDefault(j => j.Id == id));

    Task<JobOrder?> IGadgetRepository.GetJobByBillAsync(Guid saleId, CancellationToken cancellationToken) =>
        Task.FromResult(Jobs.FirstOrDefault(j => j.BillId == saleId));

    Task<IReadOnlyList<JobOrder>> IGadgetRepository.ListJobsAsync(Guid branchId, string? text, bool openOnly, int take, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JobOrder>>(Jobs.Where(j => j.BranchId == branchId && (!openOnly || j.IsOpen || j.UnitOpen)).Take(take).ToList());

    void IGadgetRepository.Add(JobOrder job) => Stage(() => Jobs.Add(job));

    Task<Reservation?> IGadgetRepository.GetReservationAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Reservations.FirstOrDefault(r => r.Id == id));

    Task<Reservation?> IGadgetRepository.GetReservationBySaleAsync(Guid saleId, CancellationToken cancellationToken) =>
        Task.FromResult(Reservations.FirstOrDefault(r => r.SaleId == saleId));

    Task<IReadOnlyList<Reservation>> IGadgetRepository.ListReservationsAsync(Guid branchId, string? text, bool openOnly, int take,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Reservation>>(Reservations.Where(r => r.BranchId == branchId && (!openOnly || r.Status == ReservationStatus.Open))
            .Take(take).ToList());

    void IGadgetRepository.Add(Reservation reservation) => Stage(() => Reservations.Add(reservation));

    Task<Installment?> IGadgetRepository.GetInstallmentAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Installments.FirstOrDefault(i => i.Id == id));

    Task<Installment?> IGadgetRepository.GetInstallmentBySaleAsync(Guid saleId, CancellationToken cancellationToken) =>
        Task.FromResult(Installments.FirstOrDefault(i => i.SaleId == saleId));

    Task<IReadOnlyList<Installment>> IGadgetRepository.ListInstallmentsAsync(Guid branchId, bool owedOnly, int take, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Installment>>(Installments.Where(i => i.BranchId == branchId && (!owedOnly || i.Balance != Money.Zero)).Take(take).ToList());

    void IGadgetRepository.Add(Installment installment) => Stage(() => Installments.Add(installment));

    Task<IReadOnlyList<GroupAggregate>> IReportQueries.SalesBySalespersonAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<GroupAggregate>>(Completed(branchId, fromUtc, toUtc)
            .SelectMany(s => s.Lines.Where(l => l.SalespersonId is not null).Select(l => (Sale: s, Line: l))).GroupBy(x => x.Line.SalespersonId)
            .Select(g => new GroupAggregate(g.Key.ToString()!, g.First().Line.SalespersonName!, null, g.Sum(x => x.Line.QuantityInBase.Value),
                g.Sum(x => x.Line.Net.Amount), 0, g.Sum(x => x.Line.CostAmount.Amount), g.Select(x => x.Sale.Id).Distinct().Count())).ToList());
}

internal sealed class FakeGadgetApi : ICloudGadgetApi
{
    public Task<PullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PullResponse("store", after, false, []));

    public Task<SerialLookupResponse> FindSerialAsync(string serial, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SerialLookupResponse([]));
}
