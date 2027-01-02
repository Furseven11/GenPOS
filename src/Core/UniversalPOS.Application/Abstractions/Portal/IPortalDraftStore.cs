namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 32: a delivery the owner has not finished typing. Not a record of the business: nothing is in the stock until it is received.

/// <summary>One line exactly as typed, also when it is wrong or half filled in.</summary>
public sealed record PortalDraftLine(string Item, string Quantity, string Cost, string Remark, string Serials = "", string Expires = "");

public sealed record PortalDraftContent(string Store, string Supplier, string Reference, string Notes, string Paid, string PaidAmount, string Due,
    IReadOnlyList<PortalDraftLine> Lines, string Service = "");

/// <param name="Id">The delivery's own id, so receiving it twice still counts once.</param>
/// <param name="Page">The page that kept it last. A page may only write over what it opened itself.</param>
public sealed record PortalDeliveryDraft(Guid Id, Guid Page, DateTimeOffset KeptAt, int Items, PortalDraftContent Content);

public interface IPortalDraftStore
{
    /// <summary>Newest first; what was received meanwhile is left out.</summary>
    Task<IReadOnlyList<PortalDeliveryDraft>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<PortalDeliveryDraft?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);

    /// <param name="basis">The page whose version this one started from.</param>
    /// <returns>False when another page kept it since.</returns>
    Task<bool> KeepAsync(Guid tenantId, Guid userId, PortalDeliveryDraft draft, Guid? basis, CancellationToken cancellationToken = default);

    Task DropAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
}
