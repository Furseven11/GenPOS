using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Purchasing;

/// <summary>Purchase orders: draft, send (as text), receive into a delivery, cancel.</summary>
public sealed class PurchaseOrderHandler(
    IAuthorizationService authorization,
    IPurchaseOrderRepository orders,
    ISupplierRepository suppliers,
    SupplierLedgerService ledgerService,
    IProductRepository products,
    IUnitRepository units,
    IStockDocumentRepository documents,
    IBusinessProfileRepository profiles,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<Guid> SaveAsync(SavePurchaseOrderCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.PurchasesManage, command.ApprovalId, cancellationToken);
        var supplier = await ledgerService.LoadAsync(actor, command.SupplierId, cancellationToken);
        if (!supplier.IsActive)
        {
            throw new ValidationException($"{supplier.Name} is inactive.");
        }

        var existing = command.OrderId is { } id ? await LoadAsync(actor, id, cancellationToken) : null;
        var lines = new List<PurchaseOrderLine>();
        foreach (var input in command.Lines ?? [])
        {
            var product = await products.GetAsync(input.ProductId, cancellationToken);
            if (product is null || product.TenantId != actor.TenantId || product.Type != ProductType.Stock)
            {
                throw new ValidationException("Only stock items can be ordered.");
            }

            if (product.Units.All(u => u.UnitId != input.UnitId))
            {
                throw new ValidationException($"{product.Name}: choose one of its units.");
            }

            lines.Add(SupplierLedgerService.Rule(() => new PurchaseOrderLine(product.Id, input.UnitId, new Quantity(input.Quantity),
                new Money(input.ExpectedUnitCost))));
        }

        var now = clock.UtcNow;
        PurchaseOrder? order = existing;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (order is null)
            {
                var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, "PO", ct);
                order = SupplierLedgerService.Rule(() => new PurchaseOrder(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, number, supplier.Id,
                    command.ExpectedOn, command.Notes, now, actor.UserId));
                orders.Add(order);
            }

            SupplierLedgerService.Rule(() =>
            {
                order.Edit(supplier.Id, command.ExpectedOn, command.Notes, lines, now);
                if (command.MarkOrdered)
                {
                    order.MarkOrdered(now);
                }

                return true;
            });
            await outbox.EnqueueAsync(PurchasingEvents.PurchaseOrderSaved, "purchase_order", order.Id, Payload(order), ct);
            await auditLog.AppendAsync(new AuditEntry(command.MarkOrdered ? "purchase_order.ordered" : "purchase_order.saved", "purchase_order", order.Id,
                actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(new
                {
                    order.Number, supplier = supplier.Code, lines = order.Lines.Count, total = order.ExpectedTotal.Amount, approvedBy = actor.ApprovedBy,
                })), ct);
        }, cancellationToken);
        return order!.Id;
    }

    public async Task CancelAsync(Guid orderId, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.PurchasesManage, approvalId, cancellationToken);
        var order = await LoadAsync(actor, orderId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            SupplierLedgerService.Rule(() =>
            {
                order.Cancel(clock.UtcNow);
                return true;
            });
            await outbox.EnqueueAsync(PurchasingEvents.PurchaseOrderSaved, "purchase_order", order.Id, Payload(order), ct);
            await auditLog.AppendAsync(new AuditEntry("purchase_order.cancelled", "purchase_order", order.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null, AuditJson.Of(new { order.Number, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<PurchaseOrderRow>> ListAsync(bool openOnly, int take = 200, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SuppliersView, null, cancellationToken);
        var list = await orders.ListAsync(actor.BranchId, openOnly, Math.Clamp(take, 1, 1000), cancellationToken);
        var names = (await suppliers.ListByIdsAsync(list.Select(o => o.SupplierId).Distinct().ToList(), cancellationToken)).ToDictionary(s => s.Id, s => s.Name);
        var zone = await ledgerService.ZoneAsync(actor.BranchId, cancellationToken);
        return list.Select(o => new PurchaseOrderRow(o.Id, o.Number, names.GetValueOrDefault(o.SupplierId, "?"), o.Status,
            StoreTime.ToLocal(o.CreatedAt, zone), o.ExpectedOn, o.ExpectedTotal.Amount, o.Lines.Count)).ToList();
    }

    public async Task<PurchaseOrderDetails> GetAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SuppliersView, null, cancellationToken);
        var o = await LoadAsync(actor, orderId, cancellationToken);
        var supplier = await suppliers.GetAsync(o.SupplierId, cancellationToken);
        var items = (await products.ListByIdsAsync(o.Lines.Select(l => l.ProductId).Distinct().ToList(), cancellationToken)).ToDictionary(p => p.Id);
        var codes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Code);
        var lines = o.Lines.Select(l =>
        {
            var p = items.GetValueOrDefault(l.ProductId);
            return new PurchaseOrderLineView(l.LineNumber, l.ProductId, p?.Sku ?? "?", p?.Name ?? "?", l.UnitId, codes.GetValueOrDefault(l.UnitId, "?"),
                l.QuantityOrdered.Value, l.QuantityReceived.Value, l.Open.Value, l.ExpectedUnitCost.Amount);
        }).ToList();
        var profile = await profiles.GetByTenantAsync(actor.TenantId, cancellationToken);
        var text = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"PURCHASE ORDER {o.Number}")
            .AppendLine(CultureInfo.InvariantCulture, $"From: {profile?.DisplayName ?? "Store"}")
            .AppendLine(CultureInfo.InvariantCulture, $"To: {supplier?.Name}")
            .AppendLine(o.ExpectedOn is { } d ? string.Create(CultureInfo.InvariantCulture, $"Deliver by: {d:MMM d, yyyy}") : "Deliver by: as agreed");
        foreach (var l in lines)
        {
            var cost = l.ExpectedUnitCost > 0 ? string.Create(CultureInfo.InvariantCulture, $" @ {l.ExpectedUnitCost:N2}") : string.Empty;
            text.AppendLine(CultureInfo.InvariantCulture, $"- {l.Ordered:0.###} {l.UnitCode} {l.Name}{cost}");
        }

        if (o.ExpectedTotal > Money.Zero)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Estimated total: {o.ExpectedTotal.Amount:N2}");
        }

        if (o.Notes is not null)
        {
            text.AppendLine(o.Notes);
        }

        return new PurchaseOrderDetails(o.Id, o.Number, o.SupplierId, supplier?.Name ?? "?", o.Status, o.ExpectedOn, o.Notes, o.ExpectedTotal.Amount, lines,
            text.ToString().TrimEnd());
    }

    /// <summary>Starts a delivery draft for the order's open quantities at the expected costs; the delivery screen edits and posts it.</summary>
    public async Task<Guid> StartDeliveryAsync(Guid orderId, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryReceive, approvalId, cancellationToken);
        var o = await LoadAsync(actor, orderId, cancellationToken);
        if (!o.IsOpen)
        {
            throw new ValidationException($"{o.Number} is not open for receiving.");
        }

        var supplier = await suppliers.GetAsync(o.SupplierId, cancellationToken);
        var items = (await products.ListByIdsAsync(o.Lines.Select(l => l.ProductId).Distinct().ToList(), cancellationToken)).ToDictionary(p => p.Id);
        var now = clock.UtcNow;
        var doc = SupplierLedgerService.Rule(() =>
        {
            var d = new StockDocument(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, StockDocumentType.Delivery, now, actor.UserId);
            d.SetHeader(supplier?.Name, null, null, $"For {o.Number}", now);
            d.SetSupplier(o.SupplierId, o.Id, now);
            d.ReplaceLines(o.Lines.Where(l => l.Open > Quantity.Zero && items.ContainsKey(l.ProductId)).Select(l =>
                new StockDocumentLine(l.ProductId, l.UnitId, l.Open, new Quantity(l.Open.Value * items[l.ProductId].QuantityInBase(l.UnitId).Value),
                    l.ExpectedUnitCost, StockLineDirection.In)), now);
            return d;
        });
        await unitOfWork.ExecuteAsync(_ =>
        {
            documents.Add(doc);
            return Task.CompletedTask;
        }, cancellationToken);
        return doc.Id;
    }

    private async Task<PurchaseOrder> LoadAsync(Actor actor, Guid id, CancellationToken ct)
    {
        var o = await orders.GetAsync(id, ct);
        if (o is null || o.TenantId != actor.TenantId || o.BranchId != actor.BranchId)
        {
            throw new ValidationException("Purchase order not found.");
        }

        return o;
    }

    internal static object Payload(PurchaseOrder o) => new
    {
        o.Id, o.TenantId, o.BranchId, o.DeviceId, o.Number, o.SupplierId, Status = o.Status.ToString(), o.ExpectedOn, o.Notes, o.OrderedAt, o.RowVersion,
        Lines = o.Lines.Select(l => new
        {
            l.LineNumber, l.ProductId, l.UnitId, Ordered = l.QuantityOrdered.Value, Received = l.QuantityReceived.Value, Cost = l.ExpectedUnitCost.Amount,
        }),
    };
}
