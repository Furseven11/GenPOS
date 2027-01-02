using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Inventory;

/// <summary>
/// Goods of one item that carry the same expiration date (docs/SPRINT-51.md): what one delivery line brought in, or what the owner found on the
/// shelf. Only ever closed, never changed; a wrong date is closed and a new record made. It never changes the stock itself, and how much of it is
/// left is worked out by <see cref="ExpiryEstimate"/>.
/// </summary>
public sealed class StockExpiry : Entity, ITenantOwned
{
    public StockExpiry(Guid id, Guid tenantId, Guid branchId, Guid productId, BusinessArea area, DateOnly expiresOn, Quantity quantity,
        Guid? movementId, Guid? documentId, DateTimeOffset createdAt, DateTimeOffset? closedAt = null)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        Area = ServiceRules.IsOne(area) ? area : throw new DomainException("Choose one service.");
        if (!IsPossible(expiresOn))
        {
            throw new DomainException("Check the year of the expiration date.");
        }

        ExpiresOn = expiresOn;
        Quantity = quantity > Quantity.Zero ? quantity : throw new DomainException("The quantity must be more than zero.");
        MovementId = movementId;
        DocumentId = documentId;
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        ClosedAt = closedAt is { } at ? Guard.Utc(at, nameof(closedAt)) : null;
    }

    private StockExpiry() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid ProductId { get; private set; }

    public BusinessArea Area { get; private set; }

    /// <summary>The last day it may be sold.</summary>
    public DateOnly ExpiresOn { get; private set; }

    /// <summary>Base units that had this date when it was written down.</summary>
    public Quantity Quantity { get; private set; }

    /// <summary>The stock change that brought it in; null when the date was added to stock already there.</summary>
    public Guid? MovementId { get; private set; }

    public Guid? DocumentId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Taken out of stock, or its date removed.</summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>A note of this device only: it expired a while ago and was sold out before that, so nobody has to look at it again.</summary>
    public bool UsedUp { get; private set; }

    public bool IsOpen => ClosedAt is null;

    /// <summary>Closing twice, e.g. on two counters, is the same as once: the first one counts.</summary>
    public void Close(DateTimeOffset now) => ClosedAt ??= Guard.Utc(now, nameof(now));

    /// <summary>A typing mistake such as the year 0027 or 2207.</summary>
    public static bool IsPossible(DateOnly date) => date.Year is >= 2000 and < 2100;
}
