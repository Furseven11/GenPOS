using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Food;

public enum SelfOrderSource
{
    Kiosk = 0,

    /// <summary>The customer's own phone, with the QR code of the store.</summary>
    Phone = 1,
}

public enum SelfOrderStatus
{
    Waiting = 0,
    Paid = 1,
    Removed = 2,
    Expired = 3,
}

/// <summary>
/// What a customer picked on a kiosk or their own phone and still has to pay at the counter (docs/SPRINT-19.md). It is a request and not a sale: no
/// series number, no stock, in no total. Kept on the till that received it and never uploaded; the sale it becomes is.
/// The cart is JSON written by the Application layer, like a held cart.
/// </summary>
public sealed class SelfOrder : Entity, ITenantOwned
{
    public const int NameMaxLength = 40;
    public const int SourceNameMaxLength = 40;

    /// <summary>Letter of the numbers customers get. The kitchen's order letters are set per device, so the word "Q" may repeat there, but
    /// those numbers are only given after payment.</summary>
    public const string CodeLetter = "Q";

    public SelfOrder(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid requestId, int number, SelfOrderSource source, string sourceName,
        OrderType orderType, string? name, string cartJson, int itemCount, Money total, DateTimeOffset placedAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        RequestId = Guard.NotEmpty(requestId, nameof(requestId));
        if (number < 1)
        {
            throw new DomainException("An order number starts at 1.");
        }

        if (orderType is not (OrderType.DineIn or OrderType.TakeOut))
        {
            throw new DomainException("Choose dine-in or take-out.");
        }

        Number = number;
        Source = source;
        SourceName = Guard.Required(sourceName, "Kiosk name", SourceNameMaxLength);
        OrderType = orderType;
        Name = Guard.Optional(name, "Name", NameMaxLength);
        CartJson = Guard.Required(cartJson, "Cart", HeldCart.MaxJsonLength);
        ItemCount = itemCount;
        Total = total;
        PlacedAt = Guard.Utc(placedAt, nameof(placedAt));
        Status = SelfOrderStatus.Waiting;
    }

    private SelfOrder() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    /// <summary>Made by the customer's device: sending the same order again finds this one.</summary>
    public Guid RequestId { get; private set; }

    /// <summary>Counts from 1 every day.</summary>
    public int Number { get; private set; }

    public string Code => $"{CodeLetter}{Number}";

    public SelfOrderSource Source { get; private set; }

    public string SourceName { get; private set; } = null!;

    public OrderType OrderType { get; private set; }

    public string? Name { get; private set; }

    public string CartJson { get; private set; } = null!;

    public int ItemCount { get; private set; }

    /// <summary>What the customer was shown. The till prices the cart again.</summary>
    public Money Total { get; private set; }

    public DateTimeOffset PlacedAt { get; private set; }

    public SelfOrderStatus Status { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public Guid? ClosedBy { get; private set; }

    public Guid? SaleId { get; private set; }

    /// <summary>Paid with this sale. An order that ran out of time while it was in the cart can still be paid.</summary>
    public void MarkPaid(Guid saleId, Guid userId, DateTimeOffset now)
    {
        if (Status == SelfOrderStatus.Paid)
        {
            throw new DomainException($"Order {Code} was already paid. Clear this order.");
        }

        SaleId = Guard.NotEmpty(saleId, nameof(saleId));
        Close(SelfOrderStatus.Paid, userId, now);
    }

    public void Remove(Guid userId, DateTimeOffset now)
    {
        if (Status != SelfOrderStatus.Waiting)
        {
            throw new DomainException($"Order {Code} is no longer waiting.");
        }

        Close(SelfOrderStatus.Removed, userId, now);
    }

    public void Expire(DateTimeOffset now)
    {
        if (Status == SelfOrderStatus.Waiting)
        {
            Close(SelfOrderStatus.Expired, null, now);
        }
    }

    private void Close(SelfOrderStatus status, Guid? userId, DateTimeOffset now)
    {
        Status = status;
        ClosedBy = userId;
        ClosedAt = Guard.Utc(now, nameof(now));
    }
}
