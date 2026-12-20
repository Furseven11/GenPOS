using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Purchasing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Purchasing;

/// <summary>What posting a supplier delivery will write besides stock, checked before the unit of work.</summary>
internal sealed record DeliveryPlan(Supplier Supplier, PurchaseOrder? Order, IReadOnlyDictionary<int, Quantity> OrderQuantities, Money Total,
    SupplierPaymentInput? Payment, PaymentMethodSetting? Method, CashSession? Shift);

/// <summary>
/// The purchasing side of deliveries: the supplier ledger line (on terms, or paid now with the payment), the purchase order's
/// received quantities, and their reversal. Runs in the delivery's own unit of work.
/// </summary>
public sealed class PurchasingPoster(
    IPurchaseOrderRepository orders,
    ISupplierLedgerRepository ledger,
    SupplierLedgerService ledgerService,
    IOutboxWriter outbox,
    IClock clock)
{
    /// <summary>Rights a delivery post needs besides receiving stock.</summary>
    internal static IReadOnlyList<string> ExtraPermissions(SupplierPaymentInput? payment) => payment switch
    {
        null => [],
        { FromDrawer: true } => [Domain.Identity.Permissions.CashOut, Domain.Identity.Permissions.SuppliersPay],
        _ => [Domain.Identity.Permissions.SuppliersPay],
    };

    internal async Task<DeliveryPlan?> PrepareAsync(Actor actor, StockDocument doc, SupplierPaymentInput? payment, CancellationToken ct)
    {
        if (doc.Type != StockDocumentType.Delivery || doc.SupplierId is not { } supplierId)
        {
            return payment is null ? null : throw new ValidationException("Pick the supplier from the list to record a payment.");
        }

        var supplier = await ledgerService.LoadAsync(actor, supplierId, ct);
        PurchaseOrder? order = null;
        var quantities = new Dictionary<int, Quantity>();
        if (doc.PurchaseOrderId is { } orderId)
        {
            order = await orders.GetAsync(orderId, ct);
            if (order is null || order.TenantId != actor.TenantId || order.BranchId != actor.BranchId)
            {
                throw new ValidationException("Purchase order not found.");
            }

            if (!order.IsOpen)
            {
                throw new ValidationException($"{order.Number} is not open for receiving.");
            }

            if (order.SupplierId != supplierId)
            {
                throw new ValidationException($"{order.Number} is for another supplier.");
            }

            foreach (var line in doc.Lines)
            {
                var poLine = order.Lines.FirstOrDefault(l => l.ProductId == line.ProductId && l.UnitId == line.UnitId)
                             ?? throw new ValidationException($"Line {line.LineNumber} is not on {order.Number} in that unit. Receive it on a separate delivery.");
                quantities[poLine.LineNumber] = quantities.GetValueOrDefault(poLine.LineNumber) + line.Quantity;
            }
        }

        var total = new Money(doc.Lines.Sum(l => decimal.Round(l.Quantity.Value * l.UnitCost.Amount, 2, MidpointRounding.AwayFromZero)));
        PaymentMethodSetting? method = null;
        CashSession? shift = null;
        if (payment is not null)
        {
            if (total <= Money.Zero)
            {
                throw new ValidationException("Enter the costs to pay for this delivery.");
            }

            method = await ledgerService.MethodAsync(actor, payment, ct);
            shift = await ledgerService.DrawerAsync(actor, payment, total.Amount, ct);
        }

        return new DeliveryPlan(supplier, order, quantities, total, payment, method, shift);
    }

    /// <summary>Writes the supplier side of a posted delivery. Call inside the delivery's unit of work, after it has its number.</summary>
    internal async Task<ReceiptDocument?> WriteAsync(Actor actor, StockDocument doc, DeliveryPlan plan, PaperWidth width, CancellationToken ct)
    {
        ReceiptDocument? slip = null;
        if (plan.Total > Money.Zero)
        {
            DateOnly? due = null;
            if (plan.Payment is null && plan.Supplier.TermsDays is { } days)
            {
                var zone = await ledgerService.ZoneAsync(actor.BranchId, ct);
                due = StoreTime.Day(clock.UtcNow, zone).AddDays(days);
            }

            await ledgerService.PostAsync(actor, plan.Supplier.Id, SupplierTransactionType.Delivery, plan.Total,
                new SupplierReference("delivery", doc.Id, doc.Number), null, null, doc.Reference, null, due, null, ct);
            if (plan.Payment is not null)
            {
                var paid = await ledgerService.PayAsync(actor, plan.Supplier, plan.Total, plan.Method!, plan.Payment, plan.Shift, $"For {doc.Number}", width, ct);
                slip = paid.Slip;
            }
        }

        if (plan.Order is { } order)
        {
            SupplierLedgerService.Rule(() =>
            {
                order.Receive(plan.OrderQuantities, clock.UtcNow);
                return true;
            });
            await outbox.EnqueueAsync(PurchasingEvents.PurchaseOrderSaved, "purchase_order", order.Id, PurchaseOrderHandler.Payload(order), ct);
        }

        return slip;
    }

    /// <summary>Takes back the supplier side of a reversed delivery. Call inside the reversal's unit of work.</summary>
    internal async Task ReverseAsync(Actor actor, StockDocument original, StockDocument reversal, CancellationToken ct)
    {
        if (original.Type != StockDocumentType.Delivery || original.SupplierId is null)
        {
            return;
        }

        foreach (var line in (await ledger.ListByReferenceAsync(original.Id, ct)).Where(l => l.Type == SupplierTransactionType.Delivery))
        {
            await ledgerService.PostAsync(actor, line.SupplierId, SupplierTransactionType.DeliveryReversal, -line.Amount,
                new SupplierReference("delivery_reversal", reversal.Id, reversal.Number), null, null, $"Reversal of {original.Number}", line.Id, null, null,
                ct);
        }

        if (original.PurchaseOrderId is { } orderId && await orders.GetAsync(orderId, ct) is { } order)
        {
            var quantities = new Dictionary<int, Quantity>();
            foreach (var line in original.Lines)
            {
                if (order.Lines.FirstOrDefault(l => l.ProductId == line.ProductId && l.UnitId == line.UnitId) is { } poLine)
                {
                    quantities[poLine.LineNumber] = quantities.GetValueOrDefault(poLine.LineNumber) + line.Quantity;
                }
            }

            order.Unreceive(quantities, clock.UtcNow);
            await outbox.EnqueueAsync(PurchasingEvents.PurchaseOrderSaved, "purchase_order", order.Id, PurchaseOrderHandler.Payload(order), ct);
        }
    }
}
