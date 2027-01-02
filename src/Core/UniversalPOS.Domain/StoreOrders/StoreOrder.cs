using System.Text.Json;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.StoreOrders;

public enum StoreOrderStatus
{
    /// <summary>The staff did not answer yet; nothing is held.</summary>
    New = 0,

    /// <summary>Accepted: its items are held until <see cref="StoreOrder.HeldUntil"/>.</summary>
    Held = 1,
    Paid = 2,

    /// <summary>The staff said that some of it, or all, is not available.</summary>
    NotAvailable = 3,

    /// <summary>By the customer.</summary>
    Cancelled = 4,

    /// <summary>Nobody answered in time.</summary>
    Expired = 5,

    /// <summary>The customer did not come.</summary>
    NotCollected = 6,

    /// <summary>The staff let the held items go.</summary>
    Released = 7,
}

/// <param name="InBase">The whole line in the product's base unit.</param>
/// <param name="Amount">What the customer was told the line costs.</param>
/// <param name="Counted">The store counts its stock, so the line can be held.</param>
/// <param name="Available">False once the staff said it can't be had.</param>
public sealed record StoreOrderLine(Guid ProductId, Guid UnitId, string Name, int Quantity, decimal InBase, decimal Price, decimal Amount, string? Photo,
    BusinessArea Area, bool Counted, bool Available = true);

/// <summary>
/// What a customer wants to pick up and pay at the counter (docs/SPRINT-48.md). A request and not a sale: no series number, no stock, in no total.
/// Kept only on the counter that got it and never uploaded. The customer's name and number are deleted soon after it ends.
/// </summary>
public sealed class StoreOrder : Entity, ITenantOwned
{
    public const int NameMaxLength = 40;
    public const int MobileMaxLength = 20;
    public const int LinkLength = 22;
    public const int PhoneMaxLength = 64;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public StoreOrder(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid requestId, int number, string link, string phone, string poster, string name,
        string? mobile, IReadOnlyList<StoreOrderLine> lines, Money total, DateTimeOffset pickUpAt, DateTimeOffset answerBy, DateTimeOffset placedAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        RequestId = Guard.NotEmpty(requestId, nameof(requestId));
        if (number < 1 || lines is not { Count: > 0 })
        {
            throw new DomainException("An order needs a number and items.");
        }

        if (link is not { Length: LinkLength })
        {
            throw new DomainException("An order needs its own link.");
        }

        Number = number;
        Link = link;
        Phone = Guard.Required(phone, "Phone", PhoneMaxLength);
        Poster = Guard.Required(poster, "Poster", StoreOrderSettings.MaxPosterName);
        Name = Guard.Required(name, "Your name", NameMaxLength);
        Mobile = Guard.Optional(mobile, "Mobile number", MobileMaxLength);
        LinesJson = JsonSerializer.Serialize(lines, Json);
        ItemCount = lines.Sum(l => l.Quantity);
        Total = total;
        PickUpAt = Guard.Utc(pickUpAt, nameof(pickUpAt));
        AnswerBy = Guard.Utc(answerBy, nameof(answerBy));
        PlacedAt = Guard.Utc(placedAt, nameof(placedAt));
    }

    private StoreOrder() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    /// <summary>Made by the customer's phone: sending the same order again finds this one.</summary>
    public Guid RequestId { get; private set; }

    /// <summary>Counts from 1 every day, together with the food orders of kiosks and phones.</summary>
    public int Number { get; private set; }

    public string Code => $"{SelfOrder.CodeLetter}{Number}";

    /// <summary>The secret of the customer's own page of this order.</summary>
    public string Link { get; private set; } = null!;

    /// <summary>A random name of the phone that sent it; empty once the order is forgotten.</summary>
    public string Phone { get; private set; } = null!;

    /// <summary>The poster it came from.</summary>
    public string Poster { get; private set; } = null!;

    public string? Name { get; private set; }

    public string? Mobile { get; private set; }

    public string LinesJson { get; private set; } = null!;

    public IReadOnlyList<StoreOrderLine> Lines => JsonSerializer.Deserialize<List<StoreOrderLine>>(LinesJson, Json) ?? [];

    public int ItemCount { get; private set; }

    /// <summary>What the customer was shown. The till prices the items again when they are paid.</summary>
    public Money Total { get; private set; }

    public DateTimeOffset PickUpAt { get; private set; }

    /// <summary>Without an answer until then it ends by itself.</summary>
    public DateTimeOffset AnswerBy { get; private set; }

    public DateTimeOffset PlacedAt { get; private set; }

    public StoreOrderStatus Status { get; private set; }

    public DateTimeOffset? HeldUntil { get; private set; }

    public DateTimeOffset? AcceptedAt { get; private set; }

    public Guid? AcceptedBy { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public Guid? ClosedBy { get; private set; }

    public Guid? SaleId { get; private set; }

    public DateTimeOffset? ErasedAt { get; private set; }

    public bool IsOpen => Status is StoreOrderStatus.New or StoreOrderStatus.Held;

    public void Accept(Guid userId, DateTimeOffset heldUntil, DateTimeOffset now)
    {
        Ensure(StoreOrderStatus.New);
        if (AnswerBy <= now)
        {
            throw new DomainException($"Order {Code} waited too long and has ended.");
        }

        Status = StoreOrderStatus.Held;
        HeldUntil = Guard.Utc(heldUntil, nameof(heldUntil));
        AcceptedAt = Guard.Utc(now, nameof(now));
        AcceptedBy = userId;
    }

    /// <summary>The customer learns which items it is about and may order again without them.</summary>
    /// <param name="lines">Numbers of the lines, from 0.</param>
    public void Refuse(IReadOnlyCollection<int> lines, Guid userId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lines);
        Ensure(StoreOrderStatus.New);
        var all = Lines;
        if (lines.Count == 0 || lines.Any(i => i < 0 || i >= all.Count))
        {
            throw new DomainException("Tick what is not available.");
        }

        LinesJson = JsonSerializer.Serialize(all.Select((l, i) => l with { Available = !lines.Contains(i) }).ToList(), Json);
        Close(StoreOrderStatus.NotAvailable, userId, now);
    }

    public void Release(Guid userId, DateTimeOffset now)
    {
        Ensure(StoreOrderStatus.Held);
        Close(StoreOrderStatus.Released, userId, now);
    }

    /// <summary>Anyone with the link may cancel before the store accepted it; afterwards only the phone that sent it.</summary>
    public bool CanCancel(string? phone) => Status == StoreOrderStatus.New || (Status == StoreOrderStatus.Held && !string.IsNullOrEmpty(phone) && phone == Phone);

    public void Cancel(DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new DomainException($"Order {Code} has ended already.");
        }

        Close(StoreOrderStatus.Cancelled, null, now);
    }

    /// <summary>Ends an order whose time is over.</summary>
    /// <returns>Whether it ended now.</returns>
    public bool EndIfLate(DateTimeOffset now)
    {
        if (Status == StoreOrderStatus.New && AnswerBy <= now)
        {
            Close(StoreOrderStatus.Expired, null, now);
            return true;
        }

        if (Status == StoreOrderStatus.Held && HeldUntil <= now)
        {
            Close(StoreOrderStatus.NotCollected, null, now);
            return true;
        }

        return false;
    }

    /// <summary>Paid with this sale. An order that ended while it was in the cart can still be paid.</summary>
    public void MarkPaid(Guid saleId, Guid userId, DateTimeOffset now)
    {
        if (Status == StoreOrderStatus.Paid)
        {
            throw new DomainException($"Order {Code} was already paid. Clear this order.");
        }

        SaleId = Guard.NotEmpty(saleId, nameof(saleId));
        Close(StoreOrderStatus.Paid, userId, now);
    }

    /// <summary>Deletes who it was for.</summary>
    public void Forget(DateTimeOffset now)
    {
        if (!IsOpen && ErasedAt is null)
        {
            (Name, Mobile, Phone) = (null, null, string.Empty);
            ErasedAt = Guard.Utc(now, nameof(now));
        }
    }

    private void Ensure(StoreOrderStatus status)
    {
        if (Status != status)
        {
            throw new DomainException(Status switch
            {
                StoreOrderStatus.Cancelled => $"The customer cancelled order {Code}.",
                StoreOrderStatus.Held => $"Order {Code} is already accepted.",
                _ => $"Order {Code} has ended already.",
            });
        }
    }

    private void Close(StoreOrderStatus status, Guid? userId, DateTimeOffset now)
    {
        Status = status;
        ClosedBy = userId;
        ClosedAt = Guard.Utc(now, nameof(now));
    }
}
