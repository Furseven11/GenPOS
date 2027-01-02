using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>Deliveries of the branch for the Delivery report (docs/SPRINT-54.md): this device's own documents, and the server's copies of all of them.</summary>
public interface IDeliveryRepository
{
    Task<IReadOnlyDictionary<Guid, BranchDelivery>> CopiesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    void Add(BranchDelivery copy);

    /// <summary>Received in the period and not cancelled, newest first.</summary>
    Task<DeliveryFacts> FactsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, BusinessArea? area, CancellationToken cancellationToken = default);
}

/// <param name="Copied">The server sent this branch's deliveries at least once.</param>
/// <param name="Open">The server's copies where it is known what is still to pay, of the whole branch.</param>
/// <param name="Account">This device's own lines with the suppliers, of the whole branch.</param>
public sealed record DeliveryFacts(IReadOnlyList<DeliveryHeader> Deliveries, ILookup<Guid, DeliveryLine> Lines, bool Copied, IReadOnlyList<OpenDelivery> Open,
    IReadOnlyList<SupplierAccountLine> Account);

/// <param name="Own">Received on this device.</param>
/// <param name="FromServer">The server has it: <paramref name="Total"/> and <paramref name="Owed"/> are the server's.</param>
public sealed record DeliveryHeader(Guid Id, string Number, DateTimeOffset ReceivedAt, bool Own, bool OnPortal, string? Counter, string? Supplier, Guid? SupplierId, string? Reference,
    string? Notes, bool FromServer, decimal Total, decimal? Owed, DateOnly? DueOn);

public sealed record OpenDelivery(Guid Id, Guid SupplierId, DateTimeOffset ReceivedAt, decimal Total, decimal Owed);

/// <param name="Uploaded">The server has it, so what it sent counts it already.</param>
public sealed record SupplierAccountLine(Guid Id, Guid SupplierId, string Type, decimal Amount, DateOnly? DueOn, Guid? DocumentId, Guid? ReversalOfId, DateTimeOffset At, bool Uploaded);
