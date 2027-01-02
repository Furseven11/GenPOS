using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Inventory;

/// <summary>
/// A delivery the branch received, as the server knows it (docs/SPRINT-54.md): from this counter, another one or the portal. Its items are the stock changes with its id.
/// It is a copy for the report: nothing is uploaded from it, and a newer copy takes its place.
/// </summary>
public sealed class BranchDelivery : Entity, ITenantOwned
{
    public BranchDelivery(Guid id, Guid tenantId, Guid branchId)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
    }

    private BranchDelivery() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    /// <summary>Null: received on the portal.</summary>
    public Guid? DeviceId { get; private set; }

    public string? Counter { get; private set; }

    public string Number { get; private set; } = string.Empty;

    public string? Supplier { get; private set; }

    public Guid? SupplierId { get; private set; }

    public string? Reference { get; private set; }

    public string? Notes { get; private set; }

    public BusinessArea Area { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Money Total { get; private set; }

    /// <summary>Still to pay; null when nobody recorded whether it was paid.</summary>
    public Money? Owed { get; private set; }

    public DateOnly? DueOn { get; private set; }

    public void Receive(Guid? deviceId, string? counter, string number, string? supplier, string? reference, string? notes, BusinessArea area, DateTimeOffset receivedAt)
    {
        DeviceId = deviceId;
        Counter = Cut(counter, 100);
        Number = Cut(number, 40) ?? string.Empty;
        Supplier = Cut(supplier, 120);
        Reference = Cut(reference, 100);
        Notes = Cut(notes, 500);
        Area = ServiceRules.IsOne(area) ? area : BusinessArea.Store;
        ReceivedAt = receivedAt.ToUniversalTime();
    }

    public void Settle(Guid? supplierId, Money total, Money? owed, DateOnly? dueOn, DateTimeOffset? cancelledAt)
    {
        SupplierId = supplierId;
        Total = total;
        Owed = owed;
        DueOn = dueOn;
        CancelledAt = cancelledAt?.ToUniversalTime();
    }

    /// <summary>The server already checked it; a newer one with longer texts must not stop the download.</summary>
    private static string? Cut(string? text, int length) => text?.Length > length ? text[..length] : text;
}
