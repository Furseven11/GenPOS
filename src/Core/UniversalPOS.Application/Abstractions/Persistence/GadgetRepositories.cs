using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Abstractions.Persistence;

/// <param name="Text">Part of a serial, product name, SKU, sale number or customer name.</param>
/// <param name="ToCheck">Only units sold without a scan or sold twice.</param>
public sealed record SerialQuery(Guid BranchId, string? Text = null, SerialState? State = null, Guid? ProductId = null, bool ToCheck = false,
    int Take = 100);

/// <summary>The serial numbers of this store (docs/SPRINT-14.md §1), with their history.</summary>
public interface ISerialRepository
{
    /// <summary>Tracked; includes a unit staged in the current unit of work.</summary>
    Task<SerialUnit?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Units of the store with this serial (or second IMEI), of any product. Read-only.</summary>
    Task<IReadOnlyList<SerialUnit>> FindAsync(Guid branchId, string serial, CancellationToken cancellationToken = default);

    /// <summary>Newest first, read-only.</summary>
    Task<IReadOnlyList<SerialUnit>> ListAsync(SerialQuery query, CancellationToken cancellationToken = default);

    /// <summary>Units a sale put with its customer that are still theirs. Read-only.</summary>
    Task<IReadOnlyList<SerialUnit>> ListBySaleAsync(Guid branchId, Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Per product, units in stock (set aside included).</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountInStockAsync(Guid branchId, CancellationToken cancellationToken = default);

    void Add(SerialUnit unit);
}

/// <summary>Quotations, job orders, reservations and installments of the store (docs/SPRINT-14.md §2 to §6).</summary>
public interface IGadgetRepository
{
    /// <summary>Tracked.</summary>
    Task<Quotation?> GetQuotationAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Quotation?> GetQuotationBySaleAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Quotations of the store, or the packages of the whole business. Newest first, read-only.</summary>
    Task<IReadOnlyList<Quotation>> ListQuotationsAsync(Guid tenantId, Guid branchId, bool packages, string? text, bool openOnly, int take,
        CancellationToken cancellationToken = default);

    void Add(Quotation quotation);

    /// <summary>Tracked.</summary>
    Task<JobOrder?> GetJobAsync(Guid id, CancellationToken cancellationToken = default);

    Task<JobOrder?> GetJobByBillAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Newest first, read-only. Open jobs include swapped units still to settle with the supplier.</summary>
    Task<IReadOnlyList<JobOrder>> ListJobsAsync(Guid branchId, string? text, bool openOnly, int take, CancellationToken cancellationToken = default);

    void Add(JobOrder job);

    /// <summary>Tracked.</summary>
    Task<Reservation?> GetReservationAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Reservation?> GetReservationBySaleAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Newest first, read-only.</summary>
    Task<IReadOnlyList<Reservation>> ListReservationsAsync(Guid branchId, string? text, bool openOnly, int take,
        CancellationToken cancellationToken = default);

    void Add(Reservation reservation);

    /// <summary>Tracked.</summary>
    Task<Installment?> GetInstallmentAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Installment?> GetInstallmentBySaleAsync(Guid saleId, CancellationToken cancellationToken = default);

    /// <summary>Oldest first, read-only.</summary>
    Task<IReadOnlyList<Installment>> ListInstallmentsAsync(Guid branchId, bool owedOnly, int take, CancellationToken cancellationToken = default);

    void Add(Installment installment);
}
