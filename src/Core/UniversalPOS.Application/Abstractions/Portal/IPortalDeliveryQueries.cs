using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Portal;

/// <param name="ReceivedAt">UTC.</param>
/// <param name="Counter">Null when it was received on the portal.</param>
public sealed record PortalDeliveryRow(Guid Id, Guid StoreId, bool OnPortal, string? Counter, string Number, string? Supplier, Guid? SupplierId, string? Reference, string? Notes,
    BusinessArea Area, DateTimeOffset ReceivedAt, DateTimeOffset? CancelledAt, decimal Total, decimal? Owed, DateOnly? DueOn, IReadOnlyList<DeliveryLine> Lines);

/// <summary>Deliveries from suppliers on the portal (docs/SPRINT-54.md). Every query filters on the tenant of the signed-in owner.</summary>
public interface IPortalDeliveryQueries
{
    /// <summary>Received in the period and not cancelled, newest first.</summary>
    /// <param name="storeId">null: all branches.</param>
    Task<IReadOnlyList<PortalDeliveryRow>> ListAsync(Guid tenantId, Guid? storeId, BusinessArea? service, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    Task<PortalDeliveryRow?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
}
