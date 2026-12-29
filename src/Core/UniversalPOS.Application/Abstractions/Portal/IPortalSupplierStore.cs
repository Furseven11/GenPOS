namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 29: what the owner's branches owe suppliers, written on the portal (docs/SPRINT-29.md). Lines are only ever added.

/// <param name="Type">A name of SupplierTransactionType.</param>
/// <param name="Amount">Above zero raises what the branch owes.</param>
public sealed record PortalSupplierLinePost(Guid Id, Guid SupplierId, string Type, decimal Amount, DateOnly? DueDate, string? Note, Guid? ReversalOfId = null);

/// <param name="OnPortal">Written on the portal; else uploaded by a counter.</param>
/// <param name="TakenBack">A later line takes it back.</param>
public sealed record PortalSupplierLine(Guid Id, Guid StoreId, Guid SupplierId, string Type, decimal Amount, DateOnly? DueDate, string? Number, string? Note,
    DateTimeOffset At, Guid? DocumentId, bool OnPortal, bool TakenBack);

public interface IPortalSupplierStore
{
    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<PortalSupplierLine>> LinesAsync(Guid tenantId, Guid supplierId, int max, CancellationToken cancellationToken = default);

    Task<PortalSupplierLine?> LineAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>What a portal delivery wrote in the supplier's account.</summary>
    Task<IReadOnlyList<PortalSupplierLine>> OfDocumentAsync(Guid tenantId, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Adds a payment, or takes one back. The same id twice is saved once.</summary>
    Task<PortalStockPosted> PostAsync(Guid tenantId, Guid storeId, Guid userId, PortalSupplierLinePost line, DateTimeOffset at, CancellationToken cancellationToken = default);
}
