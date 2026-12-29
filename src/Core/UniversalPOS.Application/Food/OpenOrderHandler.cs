using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Food;

/// <summary>
/// Open orders and kitchen tickets (Sprint 08e Step 2): serve first, pay later. An order is opened by number and an optional
/// name (no tables), items are added at any time, "Send to kitchen" prints only what is new, per station. A sent item can't
/// be changed or removed: it is cancelled with a reason and a manager's approval, which prints a CANCEL ticket. Items can
/// be moved between orders and orders merged. Paying goes through the normal checkout, which closes the order in the same
/// transaction as the sale.
/// </summary>
public sealed partial class OpenOrderHandler(
    IAuthorizationService authorization,
    CartPricer pricer,
    IOpenOrderRepository orders,
    IKitchenTicketRepository tickets,
    IFoodSettingsRepository foodSettings,
    Licensing.LicenceGate licences,
    IProductRepository products,
    ICategoryRepository categories,
    IUserRepository users,
    IBranchRepository branches,
    IBusinessProfileRepository profiles,
    IAppSettingsRepository appSettings,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const int MaxOpenOrders = 200;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---- Reads ----
    public async Task<IReadOnlyList<OpenOrderRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodOrders, null, cancellationToken);
        var open = await orders.ListOpenAsync(actor.DeviceId, cancellationToken);
        var people = await PeopleAsync(actor, cancellationToken);
        var rows = new List<OpenOrderRow>();
        foreach (var o in open.Where(o => o.TenantId == actor.TenantId && o.BranchId == actor.BranchId))
        {
            var data = Read(o);
            var cart = ToCart(data, o.OrderType);
            decimal? total = null;
            try
            {
                total = cart.Lines.Count == 0 ? 0 : (await pricer.PriceAsync(actor, cart, cancellationToken)).Cart.Total;
            }
            catch (ValidationException)
            {
                // A product lost its price or was made inactive; the list still shows the order.
            }

            rows.Add(new OpenOrderRow(o.Id, o.Label, o.OrderType, o.GuestCount, o.OpenedAt, cart.Lines.Count(l => l.AddOnOf is null), total,
                data.Lines.Count(l => l.IsLive && !l.IsSent), people.GetValueOrDefault(o.OpenedBy) ?? "?", data.BillPrints > 0,
                data.PaymentList.Sum(p => p.Total)));
        }

        return rows;
    }

    public async Task<OpenOrderView> GetAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodOrders, null, cancellationToken);
        var order = await LoadAsync(actor, orderId, cancellationToken);
        var food = await SettingsForOrdersAsync(actor, cancellationToken);
        return View(order, food);
    }

    // ---- Open / save ----
    /// <summary>Opens a new order (no id) or saves the till's cart into an open order. Sent items must come back unchanged.</summary>
    public async Task<OpenOrderView> SaveAsync(SaveOpenOrderCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.FoodOrders, null, cancellationToken);
        var order = command.OrderId is { } id ? await LoadAsync(actor, id, cancellationToken) : null;
        var food = order is null ? await RequireCarinderiaAsync(actor, cancellationToken) : await SettingsForOrdersAsync(actor, cancellationToken);
        if (order is not null && command.Version is { } version && version != order.RowVersion)
        {
            throw new ValidationException($"Order {order.Label} was changed since it was opened. Open it again.");
        }

        if (order is null && (await orders.ListOpenAsync(actor.DeviceId, cancellationToken)).Count >= MaxOpenOrders)
        {
            throw new ValidationException($"At most {MaxOpenOrders} open orders on one device. Pay or close some first.");
        }

        var now = clock.UtcNow;
        var before = order is null ? null : Read(order);
        var existing = before?.Lines ?? [];
        var lines = MergeLines(actor, existing, command.Cart.Lines, now);
        if (lines.All(l => !l.IsLive))
        {
            throw new ValidationException("Add the items first.");
        }

        if (lines.Count > Sale.MaxLines)
        {
            throw new ValidationException($"An order can have at most {Sale.MaxLines} lines.");
        }

        var data = new OrderData(lines, command.Cart.PriceMode, command.Cart.SaleDiscount, command.Cart.SaleDiscountPercent,
            Clean(command.Cart.CustomerName), command.Cart.CustomerId, before?.Payments, before?.BillPrints ?? 0, before?.BillPrintedAt,
            command.OrderType == OrderType.Delivery ? command.Cart.ChannelId : null,
            command.OrderType == OrderType.Delivery ? Clean(command.Cart.ChannelOrderId) : null);
        data = await SnapshotAsync(actor, data, command.OrderType, cancellationToken);
        var json = JsonSerializer.Serialize(data, Json);
        var name = Clean(command.Name);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (order is null)
            {
                var number = await orders.LastNumberAsync(actor.DeviceId, await DayStartAsync(actor, now, ct), ct) + 1;
                order = Rule(() => new OpenOrder(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number, name,
                    command.OrderType, command.GuestCount, json, now));
                orders.Add(order);
                await auditLog.AppendAsync(new AuditEntry("food.order.opened", "open_order", order.Id, actor.TenantId, actor.BranchId,
                    actor.DeviceId, actor.UserId, null, AuditJson.Of(new { order = order.Label, type = order.OrderType.ToString() })), ct);
            }
            else
            {
                var o = order;
                Rule(() => o.Update(name, command.OrderType, command.GuestCount, json, actor.UserId, now));
            }

            await outbox.EnqueueAsync(OpenOrderEvents.Saved, "open_order", order.Id, Payload(order, data), ct);
        }, cancellationToken);
        return View(order!, food);
    }

    // ---- Bill ----
    /// <summary>
    /// Prints the bill of the order as saved (Step 3), with the till's SC/PWD entry when given and the service charge. The
    /// first print is "BILL", later ones "BILL REPRINT"; the order is marked bill printed. No series number is used.
    /// </summary>
    public async Task<BillResult> PrintBillAsync(PrintBillCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.FoodOrders, null, cancellationToken);
        var food = await SettingsForOrdersAsync(actor, cancellationToken);
        var order = await LoadAsync(actor, command.OrderId, cancellationToken);
        var data = Read(order);
        var cart = ToCart(data, order.OrderType);
        cart = cart with
        {
            Special = command.Special,
            Lines = cart.Lines.Select(l => command.Picks is not null && command.Picks.TryGetValue(l.OrderLineId!.Value, out var p) ? l with { Picks = p } : l)
                .ToList(),
        };
        if (cart.Lines.Count == 0)
        {
            throw new ValidationException($"Order {order.Label} has nothing left to pay.");
        }

        var priced = (await pricer.PriceAsync(actor, cart, cancellationToken)).Cart;
        var now = clock.UtcNow;
        var branch = await branches.GetAsync(actor.BranchId, cancellationToken);
        var profile = await profiles.GetByTenantAsync(actor.TenantId, cancellationToken);
        var zone = StoreTime.Zone(branch?.TimeZone);
        var server = (await PeopleAsync(actor, cancellationToken)).GetValueOrDefault(order.OpenedBy) ?? string.Empty;
        var prints = data.BillPrints + 1;
        var updated = data with { BillPrints = prints, BillPrintedAt = now };
        var document = BillBuilder.Build(new BillData(new DocumentHeaderData(profile?.DisplayName ?? "Store", branch?.Name ?? string.Empty, branch?.Address),
            order.Label, order.OrderType, order.GuestCount, server, StoreTime.ToLocal(now, zone), prints > 1, priced, data.PaymentList,
            priced.SpecialNote, ReceiptBuilder.ChannelText(priced.ChannelName, data.ChannelOrderId)), width);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            order.SetLines(JsonSerializer.Serialize(updated, Json), actor.UserId, now);
            await outbox.EnqueueAsync(OpenOrderEvents.Saved, "open_order", order.Id, Payload(order, updated), ct);
            await auditLog.AppendAsync(new AuditEntry(prints > 1 ? "food.bill.reprinted" : "food.bill.printed", "open_order", order.Id, actor.TenantId,
                actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(new { order = order.Label, total = priced.Total, prints })), ct);
        }, cancellationToken);
        return new BillResult(document, priced.Total, prints, View(order, food));
    }

    // ---- Kitchen ----
    /// <summary>Prints the items not yet sent, one ticket per station, and marks them sent.</summary>
    public async Task<OpenOrderResult> SendToKitchenAsync(Guid orderId, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodOrders, null, cancellationToken);
        var food = await SettingsForOrdersAsync(actor, cancellationToken);
        if (!food.KitchenTickets)
        {
            throw new ValidationException("Kitchen tickets are off. A manager can turn them on in the food service settings.");
        }

        var order = await LoadAsync(actor, orderId, cancellationToken);
        var data = Read(order);
        var unsent = data.Lines.Where(l => l.IsLive && !l.IsSent).ToList();
        if (unsent.Count == 0)
        {
            throw new ValidationException("Nothing new to send to the kitchen.");
        }

        var now = clock.UtcNow;
        var station = await StationResolverAsync(actor, food, data.Lines.Select(l => l.ProductId), cancellationToken);
        var byId = data.Lines.ToDictionary(l => l.Id);
        var context = await TicketContextAsync(actor, order, now, cancellationToken);
        var prints = new List<KitchenTicketPrint>();
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await tickets.LastNumberAsync(actor.DeviceId, await DayStartAsync(actor, now, ct), ct) + 1;
            var sentIds = unsent.Select(l => l.Id).ToHashSet();
            var groups = unsent.GroupBy(l => station(RootOf(l, byId).ProductId));
            foreach (var g in groups)
            {
                var items = TicketLines(g.ToList(), byId, sentIds, l => l.ActiveQuantity);
                await AddTicketAsync(actor, order, number, KitchenTicketKind.Order, g.Key, items, null, now, ct);
                prints.Add(new KitchenTicketPrint(g.Key.Id, g.Key.Name, KitchenTicketBuilder.Build(context with
                {
                    StationName = g.Key.Name,
                    TicketNumber = number,
                    Lines = items,
                }, width)));
            }

            var lines = data.Lines.Select(l => sentIds.Contains(l.Id) ? l with { SentAt = now, TicketNumber = number } : l).ToList();
            var updated = data with { Lines = lines };
            order.SetLines(JsonSerializer.Serialize(updated, Json), actor.UserId, now);
            await outbox.EnqueueAsync(OpenOrderEvents.Saved, "open_order", order.Id, Payload(order, updated), ct);
            await auditLog.AppendAsync(new AuditEntry("food.order.sent", "open_order", order.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { order = order.Label, ticket = number, items = unsent.Count })), ct);
        }, cancellationToken);
        return new OpenOrderResult(View(order, food), prints);
    }

    /// <summary>Cancels all or part of an item that was sent to the kitchen (with its add-ons): reason and manager approval.</summary>
    public async Task<OpenOrderResult> CancelLineAsync(CancelOrderLineCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var signedIn = authorization.RequireSignedIn();
        var preview = await LoadAsync(signedIn, command.OrderId, cancellationToken);
        var line = Read(preview).Lines.FirstOrDefault(l => l.Id == command.LineId && l.IsLive)
                   ?? throw new ValidationException("That item is not on the order.");
        if (!line.IsSent)
        {
            throw new ValidationException($"{line.Name} was not sent to the kitchen yet: remove it from the cart instead.");
        }

        if (line.AddOnOfId is not null)
        {
            throw new ValidationException($"{line.Name} is an add-on: cancel the item it belongs to.");
        }

        var reason = Reason(command.Reason);
        if (command.Quantity <= 0 || command.Quantity > line.ActiveQuantity)
        {
            throw new ValidationException($"Cancel 1 to {line.ActiveQuantity:0.###} of {line.Name}.");
        }

        var actor = await authorization.EnsureAsync(Permissions.FoodCancelSent, command.ApprovalId, cancellationToken);
        var food = await SettingsForOrdersAsync(actor, cancellationToken);
        var order = await LoadAsync(actor, command.OrderId, cancellationToken);
        var data = Read(order);
        var now = clock.UtcNow;
        var (lines, cancelled) = Cancel(data.Lines, line.Id, command.Quantity);
        var prints = await CancelTicketsAsync(actor, food, order, data.Lines, cancelled, reason, now, width, async ct =>
        {
            var updated = data with { Lines = lines };
            order.SetLines(JsonSerializer.Serialize(updated, Json), actor.UserId, now);
            await outbox.EnqueueAsync(OpenOrderEvents.Saved, "open_order", order.Id, Payload(order, updated), ct);
            await auditLog.AppendAsync(new AuditEntry("food.order.item_cancelled", "open_order", order.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null,
                AuditJson.Of(new { order = order.Label, item = line.Name, quantity = command.Quantity, reason, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return new OpenOrderResult(View(order, food), prints);
    }

    /// <summary>Cancels a whole order. Items already sent need a manager and print CANCEL tickets.</summary>
    public async Task<OpenOrderResult> CancelOrderAsync(CancelOpenOrderCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var signedIn = authorization.RequireSignedIn();
        var preview = await LoadAsync(signedIn, command.OrderId, cancellationToken);
        var anySent = Read(preview).Lines.Any(l => l.IsLive && l.IsSent);
        var reason = Reason(command.Reason);
        var actor = anySent
            ? await authorization.EnsureAsync(Permissions.FoodCancelSent, command.ApprovalId, cancellationToken)
            : await authorization.EnsureAsync(Permissions.FoodOrders, null, cancellationToken);
        var food = await SettingsForOrdersAsync(actor, cancellationToken);
        var order = await LoadAsync(actor, command.OrderId, cancellationToken);
        var data = Read(order);
        var now = clock.UtcNow;
        var cancelled = data.Lines.Where(l => l.IsLive && l.IsSent).Select(l => (Line: l, Quantity: l.ActiveQuantity)).ToList();
        var lines = data.Lines.Select(l => l.IsLive && l.IsSent ? l with { CancelledQuantity = l.CancelledQuantity + l.ActiveQuantity } : l).ToList();
        var prints = await CancelTicketsAsync(actor, food, order, data.Lines, cancelled, reason, now, width, async ct =>
        {
            var updated = data with { Lines = lines };
            order.SetLines(JsonSerializer.Serialize(updated, Json), actor.UserId, now);
            order.Cancel(reason, actor.UserId, now);
            await outbox.EnqueueAsync(OpenOrderEvents.Closed, "open_order", order.Id, Payload(order, updated), ct);
            await auditLog.AppendAsync(new AuditEntry("food.order.cancelled", "open_order", order.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null,
                AuditJson.Of(new { order = order.Label, sentItems = cancelled.Count, reason, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return new OpenOrderResult(null, prints);
    }

    // ---- Move / merge ----
    public async Task<OpenOrderView> MergeAsync(MergeOrdersCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.FromOrderId == command.IntoOrderId)
        {
            throw new ValidationException("Choose another order to merge with.");
        }

        var actor = await authorization.EnsureAsync(Permissions.FoodSplitMerge, command.ApprovalId, cancellationToken);
        var food = await SettingsForOrdersAsync(actor, cancellationToken);
        var from = await LoadAsync(actor, command.FromOrderId, cancellationToken);
        var into = await LoadAsync(actor, command.IntoOrderId, cancellationToken);
        var fromData = Read(from);
        var intoData = Read(into);
        var moving = fromData.Lines.Where(l => l.IsLive).ToList();
        if (moving.Any(l => l.PaidQuantity > 0) || fromData.PaymentList.Count > 0)
        {
            throw new ValidationException($"Part of order {from.Label} is already paid. Merge the other order into it instead, or pay it.");
        }

        var merged = intoData with { Lines = [.. intoData.Lines.Where(l => l.IsLive), .. moving, .. intoData.Lines.Where(l => !l.IsLive)] };
        if (merged.Lines.Count > Sale.MaxLines)
        {
            throw new ValidationException($"An order can have at most {Sale.MaxLines} lines.");
        }

        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            into.Update(into.Name, into.OrderType, into.GuestCount + from.GuestCount, JsonSerializer.Serialize(merged, Json), actor.UserId, now);
            from.MarkMerged(into.Label, actor.UserId, now);
            await outbox.EnqueueAsync(OpenOrderEvents.Saved, "open_order", into.Id, Payload(into, merged), ct);
            await outbox.EnqueueAsync(OpenOrderEvents.Closed, "open_order", from.Id, Payload(from, fromData), ct);
            await auditLog.AppendAsync(new AuditEntry("food.order.merged", "open_order", into.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { from = from.Label, into = into.Label, items = moving.Count, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return View(into, food);
    }

    /// <summary>Moves one item and its add-ons to another open order, or to a new one. Sent items stay sent.</summary>
    public async Task<OpenOrderView> MoveLineAsync(MoveOrderLineCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.IntoOrderId == command.FromOrderId)
        {
            throw new ValidationException("Choose another order to move the item to.");
        }

        var actor = await authorization.EnsureAsync(Permissions.FoodSplitMerge, command.ApprovalId, cancellationToken);
        var food = await SettingsForOrdersAsync(actor, cancellationToken);
        var from = await LoadAsync(actor, command.FromOrderId, cancellationToken);
        var fromData = Read(from);
        var line = fromData.Lines.FirstOrDefault(l => l.Id == command.LineId && l.IsLive)
                   ?? throw new ValidationException("That item is not on the order.");
        if (line.AddOnOfId is not null)
        {
            throw new ValidationException($"{line.Name} is an add-on: move the item it belongs to.");
        }

        var moving = fromData.Lines.Where(l => l.IsLive && (l.Id == line.Id || l.AddOnOfId == line.Id)).ToList();
        if (moving.Any(l => l.PaidQuantity > 0))
        {
            throw new ValidationException($"Part of {line.Name} is already paid, so it stays on this order.");
        }

        var movingIds = moving.Select(l => l.Id).ToHashSet();
        var into = command.IntoOrderId is { } intoId ? await LoadAsync(actor, intoId, cancellationToken) : null;
        var now = clock.UtcNow;
        var remaining = fromData with { Lines = fromData.Lines.Where(l => !movingIds.Contains(l.Id)).ToList() };
        await unitOfWork.ExecuteAsync(async ct =>
        {
            OrderData target;
            if (into is null)
            {
                var number = await orders.LastNumberAsync(actor.DeviceId, await DayStartAsync(actor, now, ct), ct) + 1;
                target = new OrderData(moving, ChannelId: fromData.ChannelId);
                var name = Clean(command.NewOrderName);
                into = Rule(() => new OpenOrder(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number, name,
                    from.OrderType, 0, JsonSerializer.Serialize(target, Json), now));
                orders.Add(into);
            }
            else
            {
                var intoData = Read(into);
                target = intoData with { Lines = [.. intoData.Lines.Where(l => l.IsLive), .. moving, .. intoData.Lines.Where(l => !l.IsLive)] };
                if (target.Lines.Count > Sale.MaxLines)
                {
                    throw new ValidationException($"An order can have at most {Sale.MaxLines} lines.");
                }

                into.SetLines(JsonSerializer.Serialize(target, Json), actor.UserId, now);
            }

            from.SetLines(JsonSerializer.Serialize(remaining, Json), actor.UserId, now);
            await outbox.EnqueueAsync(OpenOrderEvents.Saved, "open_order", from.Id, Payload(from, remaining), ct);
            await outbox.EnqueueAsync(OpenOrderEvents.Saved, "open_order", into.Id, Payload(into, target), ct);
            await auditLog.AppendAsync(new AuditEntry("food.order.item_moved", "open_order", from.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { from = from.Label, into = into.Label, item = line.Name, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return View(from, food);
    }

    // ---- Payment (called by the checkout) ----
    /// <summary>
    /// Checks before the sale that every cart line is one of the order's items, at most its unpaid quantity (a split bill
    /// pays part of the order). An add-on goes with its item, in the same share. Only the whole order may carry a ₱ sale
    /// discount; a ₱ line discount can't be split.
    /// </summary>
    internal async Task<OpenOrder> CheckPaymentAsync(Actor actor, Guid orderId, CartInput cart, CancellationToken ct)
    {
        var order = await LoadAsync(actor, orderId, ct);
        var data = Read(order);
        var live = data.Lines.Where(l => l.IsLive).ToDictionary(l => l.Id);
        var mismatch = new ValidationException($"The cart doesn't match order {order.Label}. Save the order, then pay.");
        var seen = new HashSet<Guid>();
        for (var i = 0; i < cart.Lines.Count; i++)
        {
            var c = cart.Lines[i];
            if (c.OrderLineId is not { } lid || !live.TryGetValue(lid, out var l) || !seen.Add(lid) || c.ProductId != l.ProductId || c.UnitId != l.UnitId
                || c.Quantity <= 0 || c.Quantity > l.ActiveQuantity || c.OverridePrice != l.OverridePrice || c.Discount != l.Discount
                || c.DiscountPercent != l.DiscountPercent)
            {
                throw mismatch;
            }

            if (c.Quantity < l.ActiveQuantity && l.Discount > 0 && !l.DiscountPercent)
            {
                throw new ValidationException($"{l.Name} has a ₱ discount: pay all of it on one bill, or change it to a % discount.");
            }

            if (l.AddOnOfId is { } parentId)
            {
                if (c.AddOnOf is not { } pi || pi >= i || cart.Lines[pi].OrderLineId != parentId)
                {
                    throw new ValidationException($"{l.Name} goes on the same bill as the item it belongs to.");
                }

                var parent = live[parentId];
                var expected = cart.Lines[pi].Quantity == parent.ActiveQuantity
                    ? l.ActiveQuantity
                    : decimal.Round(l.ActiveQuantity * cart.Lines[pi].Quantity / parent.ActiveQuantity, 3);
                if (c.Quantity != expected)
                {
                    throw new ValidationException($"{l.Name}: pay {expected:0.###} with its item on this bill.");
                }
            }
        }

        // Every add-on of an item on this bill must come along.
        foreach (var addOn in live.Values.Where(l => l.AddOnOfId is { } p && seen.Contains(p) && !seen.Contains(l.Id)))
        {
            throw new ValidationException($"{addOn.Name} goes on the same bill as the item it belongs to.");
        }

        var whole = live.Values.All(l => seen.Contains(l.Id) && cart.Lines.First(c => c.OrderLineId == l.Id).Quantity == l.ActiveQuantity);
        if (!whole && data.SaleDiscount > 0 && !data.SaleDiscountPercent)
        {
            throw new ValidationException("The order has a ₱ sale discount: pay it on one bill, or change it to a % discount.");
        }

        if (cart.SaleDiscount != data.SaleDiscount || cart.SaleDiscountPercent != data.SaleDiscountPercent || cart.PriceMode != data.PriceMode
            || cart.ChannelId != data.ChannelId)
        {
            throw mismatch;
        }

        return order;
    }

    /// <summary>
    /// Records the paid items inside the checkout's unit of work. The order closes as paid once nothing is left; otherwise it
    /// stays open with the rest (split bill).
    /// </summary>
    internal async Task ClosePaidAsync(Actor actor, OpenOrder order, CartInput cart, Sale sale, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var data = Read(order);
        var paid = cart.Lines.Where(c => c.OrderLineId is not null).GroupBy(c => c.OrderLineId!.Value).ToDictionary(g => g.Key, g => g.Sum(c => c.Quantity));
        var lines = data.Lines.Select(l => paid.TryGetValue(l.Id, out var q) ? l with { PaidQuantity = l.PaidQuantity + q } : l).ToList();
        var updated = data with
        {
            Lines = lines,
            Payments = [.. data.PaymentList, new OrderPayment(sale.Id, sale.Number, sale.InvoiceNumber, sale.Total.Amount, now)],
        };
        order.SetLines(JsonSerializer.Serialize(updated, Json), actor.UserId, now);
        var done = updated.Lines.All(l => !l.IsLive);
        if (done)
        {
            order.MarkPaid(sale.Id, actor.UserId, now);
        }

        await outbox.EnqueueAsync(done ? OpenOrderEvents.Closed : OpenOrderEvents.Saved, "open_order", order.Id, Payload(order, updated), ct);
        await auditLog.AppendAsync(new AuditEntry(done ? "food.order.paid" : "food.order.part_paid", "open_order", order.Id, actor.TenantId,
            actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(new { order = order.Label, sale = sale.Number, bills = updated.PaymentList.Count })),
            ct);
    }

    // ---- Line rules ----
    /// <summary>
    /// Builds the order's lines from the till's cart. Lines that were sent must come back with the same item, unit, quantity,
    /// note and dish; only their price and discount may change. New and unsent lines are taken as the till has them.
    /// Fully cancelled lines are kept (hidden) for the record.
    /// </summary>
    internal List<OrderLineData> MergeLines(Actor actor, IReadOnlyList<OrderLineData> existing, IReadOnlyList<CartLineInput> input, DateTimeOffset now)
    {
        var byId = existing.Where(l => l.IsLive).ToDictionary(l => l.Id);
        var used = new HashSet<Guid>();
        var olds = new OrderLineData?[input.Count];
        var lineIds = new Guid[input.Count];
        for (var i = 0; i < input.Count; i++)
        {
            olds[i] = input[i].OrderLineId is { } lid && byId.TryGetValue(lid, out var o) && used.Add(lid) ? o : null;
            lineIds[i] = olds[i]?.Id ?? ids.NewId();
        }

        var result = new List<OrderLineData>();
        for (var i = 0; i < input.Count; i++)
        {
            var c = input[i];
            Guid? parent = null;
            if (c.AddOnOf is { } p)
            {
                if (p < 0 || p >= i)
                {
                    throw new ValidationException("An add-on must come after the item it belongs to.");
                }

                parent = lineIds[p];
            }

            var note = Clean(c.Note);
            if (olds[i] is { IsSent: true } sent)
            {
                if (sent.ProductId != c.ProductId || sent.UnitId != c.UnitId || sent.ActiveQuantity != c.Quantity || sent.Note != note
                    || sent.AddOnOfId != parent)
                {
                    throw new ValidationException($"{sent.Name} was sent to the kitchen. To change it, cancel it (manager) and add it again.");
                }

                result.Add(sent with { OverridePrice = c.OverridePrice, Discount = c.Discount, DiscountPercent = c.DiscountPercent });
                continue;
            }

            var old = olds[i];
            if (old is { PaidQuantity: > 0 } && (old.ProductId != c.ProductId || old.UnitId != c.UnitId))
            {
                throw new ValidationException($"Part of {old.Name} is already paid. Add the new item as its own line.");
            }

            // An unsent line keeps what was already paid or cancelled of it; the till shows (and edits) only the rest.
            var done = (old?.PaidQuantity ?? 0) + (old?.CancelledQuantity ?? 0);
            result.Add(new OrderLineData(lineIds[i], c.ProductId, c.UnitId, c.Quantity + done, old?.Name ?? string.Empty, old?.UnitCode ?? string.Empty,
                note, parent, c.AddOnGroupId, c.OverridePrice, c.Discount, c.DiscountPercent, c.Amount, null, null, old?.CancelledQuantity ?? 0,
                old?.AddedBy ?? actor.UserId, old?.AddedAt ?? now, old?.PaidQuantity ?? 0));
        }

        var dropped = existing.FirstOrDefault(e => e.IsLive && e.IsSent && !used.Contains(e.Id));
        if (dropped is not null)
        {
            throw new ValidationException($"{dropped.Name} was sent to the kitchen. Cancel it (manager) instead of removing it.");
        }

        result.AddRange(existing.Where(e => !e.IsLive));
        return result;
    }

    /// <summary>Cancels <paramref name="quantity"/> of a sent item and the same share of its add-ons; unsent add-ons of a fully cancelled item go.</summary>
    internal static (List<OrderLineData> Lines, List<(OrderLineData Line, decimal Quantity)> Cancelled) Cancel(
        IReadOnlyList<OrderLineData> lines, Guid lineId, decimal quantity)
    {
        var line = lines.Single(l => l.Id == lineId);
        var full = quantity == line.ActiveQuantity;
        var cancelled = new List<(OrderLineData, decimal)> { (line, quantity) };
        var result = new List<OrderLineData>();
        foreach (var l in lines)
        {
            if (l.Id == lineId)
            {
                result.Add(l with { CancelledQuantity = l.CancelledQuantity + quantity });
            }
            else if (l.AddOnOfId == lineId && l.IsLive)
            {
                if (!l.IsSent)
                {
                    if (!full)
                    {
                        result.Add(l);
                    }

                    continue;
                }

                var share = full ? l.ActiveQuantity : decimal.Round(l.ActiveQuantity * quantity / line.ActiveQuantity, 3);
                if (share > 0)
                {
                    cancelled.Add((l, share));
                }

                result.Add(l with { CancelledQuantity = l.CancelledQuantity + share });
            }
            else
            {
                result.Add(l);
            }
        }

        return (result, cancelled);
    }

    /// <summary>The cart the till shows for an order: live lines, add-ons pointing at their item's position.</summary>
    internal static CartInput ToCart(OrderData data, OrderType orderType)
    {
        var live = data.Lines.Where(l => l.IsLive).ToList();
        var index = live.Select((l, i) => (l.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var lines = live.Select(l => new CartLineInput(l.ProductId, l.UnitId, l.ActiveQuantity, l.OverridePrice, l.Discount, l.DiscountPercent,
            l.CancelledQuantity == 0 && l.PaidQuantity == 0 ? l.Amount : null, l.Note,
            l.AddOnOfId is { } p && index.TryGetValue(p, out var pi) && pi < index[l.Id] ? pi : null,
            l.AddOnOfId is not null && index.ContainsKey(l.AddOnOfId.Value) ? l.AddOnGroupId : null,
            l.Id, l.SentAt)).ToList();
        return new CartInput(data.PriceMode, lines, data.SaleDiscount, data.SaleDiscountPercent, data.CustomerName, data.CustomerId, null, orderType,
            orderType == OrderType.Delivery ? data.ChannelId : null, orderType == OrderType.Delivery ? data.ChannelOrderId : null);
    }

    /// <summary>Guests and server for a sale that pays the order: guests count on the order's first bill only (split bills).</summary>
    internal static (int Guests, Guid? Server) Covers(OpenOrder order) =>
        (Read(order).PaymentList.Count == 0 ? order.GuestCount : 0, order.OpenedBy);

    // ---- Helpers ----
    private async Task<OrderData> SnapshotAsync(Actor actor, OrderData data, OrderType orderType, CancellationToken ct)
    {
        var cart = ToCart(data, orderType);
        var priced = await pricer.PriceAsync(actor, cart, ct);
        var names = new Dictionary<Guid, (string Name, string Unit)>();
        for (var i = 0; i < cart.Lines.Count; i++)
        {
            names[cart.Lines[i].OrderLineId!.Value] = (priced.Cart.Lines[i].Name, priced.Cart.Lines[i].UnitCode);
        }

        return data with
        {
            Lines = data.Lines.Select(l => !l.IsSent && names.TryGetValue(l.Id, out var n) ? l with { Name = n.Name, UnitCode = n.Unit } : l).ToList(),
        };
    }

    private async Task<IReadOnlyList<KitchenTicketPrint>> CancelTicketsAsync(Actor actor, FoodSettings food, OpenOrder order,
        IReadOnlyList<OrderLineData> before, List<(OrderLineData Line, decimal Quantity)> cancelled, string reason, DateTimeOffset now,
        PaperWidth width, Func<CancellationToken, Task> save, CancellationToken cancellationToken)
    {
        var byId = before.ToDictionary(l => l.Id);
        var station = await StationResolverAsync(actor, food, before.Select(l => l.ProductId), cancellationToken);
        var context = await TicketContextAsync(actor, order, now, cancellationToken);
        var approver = actor.ApprovedBy is { } a ? (await PeopleAsync(actor, cancellationToken)).GetValueOrDefault(a) : null;
        var quantities = cancelled.ToDictionary(c => c.Line.Id, c => c.Quantity);
        var prints = new List<KitchenTicketPrint>();
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (cancelled.Count > 0)
            {
                var number = await tickets.LastNumberAsync(actor.DeviceId, await DayStartAsync(actor, now, ct), ct) + 1;
                foreach (var g in cancelled.Select(c => c.Line).GroupBy(l => station(RootOf(l, byId).ProductId)))
                {
                    var items = TicketLines(g.ToList(), byId, quantities.Keys.ToHashSet(), l => quantities[l.Id]);
                    await AddTicketAsync(actor, order, number, KitchenTicketKind.Cancel, g.Key, items, reason, now, ct);
                    prints.Add(new KitchenTicketPrint(g.Key.Id, g.Key.Name, KitchenTicketBuilder.Build(context with
                    {
                        StationName = g.Key.Name,
                        TicketNumber = number,
                        Lines = items,
                        IsCancel = true,
                        Reason = reason,
                        ApprovedBy = approver,
                    }, width)));
                }
            }

            await save(ct);
        }, cancellationToken);
        return prints;
    }

    private async Task AddTicketAsync(Actor actor, OpenOrder order, int number, KitchenTicketKind kind, (Guid? Id, string Name) station,
        IReadOnlyList<KitchenTicketLine> items, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        var ticket = Rule(() => new KitchenTicket(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, order.Id, number, kind,
            station.Id, station.Name, JsonSerializer.Serialize(items, Json), reason, kind == KitchenTicketKind.Cancel ? actor.ApprovedBy : null, now));
        tickets.Add(ticket);
        await outbox.EnqueueAsync(OpenOrderEvents.KitchenTicket, "kitchen_ticket", ticket.Id, new
        {
            ticket.Id,
            ticket.TenantId,
            ticket.BranchId,
            ticket.DeviceId,
            ticket.UserId,
            ticket.OrderId,
            Order = order.Label,
            ticket.Number,
            Kind = ticket.Kind.ToString(),
            ticket.StationId,
            ticket.StationName,
            Lines = items,
            ticket.Reason,
            ticket.ApprovedBy,
            ticket.CreatedAt,
        }, ct);
    }

    /// <summary>Ticket items: each item with its add-ons in this send; add-ons sent later on their own, "(for Adobo)".</summary>
    private static List<KitchenTicketLine> TicketLines(IReadOnlyList<OrderLineData> lines, IReadOnlyDictionary<Guid, OrderLineData> byId,
        IReadOnlySet<Guid> inThisTicket, Func<OrderLineData, decimal> quantity)
    {
        var result = new List<KitchenTicketLine>();
        foreach (var l in lines)
        {
            if (l.AddOnOfId is { } parent && inThisTicket.Contains(parent) && lines.Any(x => x.Id == parent))
            {
                continue; // printed under its item
            }

            var addOns = lines.Where(a => a.AddOnOfId == l.Id)
                .Select(a => quantity(a) == quantity(l) || quantity(a) == 1 ? a.Name : $"{quantity(a):0.###} x {a.Name}")
                .ToList();
            var forItem = l.AddOnOfId is { } p && byId.TryGetValue(p, out var item) ? item.Name : null;
            result.Add(new KitchenTicketLine(l.Id, quantity(l), l.UnitCode, l.Name, l.Note, addOns, forItem));
        }

        return result;
    }

    private static OrderLineData RootOf(OrderLineData line, IReadOnlyDictionary<Guid, OrderLineData> byId) =>
        line.AddOnOfId is { } p && byId.TryGetValue(p, out var parent) ? parent : line;

    /// <summary>Maps a product to its station: the first station listing its category (or a parent), else the first station.</summary>
    private async Task<Func<Guid, (Guid? Id, string Name)>> StationResolverAsync(Actor actor, FoodSettings food, IEnumerable<Guid> productIds,
        CancellationToken ct)
    {
        var stations = food.StationList;
        if (stations.Count == 0)
        {
            return _ => (null, FoodSettings.DefaultStationName);
        }

        var parents = (await categories.ListAsync(actor.TenantId, ct)).ToDictionary(c => c.Id, c => c.ParentId);
        var productCategory = (await products.ListByIdsAsync(productIds.Distinct().ToList(), ct)).ToDictionary(p => p.Id, p => p.CategoryId);
        var cache = new Dictionary<Guid, (Guid?, string)>();
        return productId =>
        {
            if (!cache.TryGetValue(productId, out var hit))
            {
                var chain = CartPricer.CategoryChain(productCategory.GetValueOrDefault(productId), parents);
                var s = stations.FirstOrDefault(st => st.CategoryIds.Any(chain.Contains)) ?? stations[0];
                hit = (s.Id, s.Name);
                cache[productId] = hit;
            }

            return hit;
        };
    }

    private async Task<KitchenTicketData> TicketContextAsync(Actor actor, OpenOrder order, DateTimeOffset now, CancellationToken ct)
    {
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);
        var server = (await PeopleAsync(actor, ct)).GetValueOrDefault(actor.UserId) ?? string.Empty;
        return new KitchenTicketData(string.Empty, false, 0, order.Label, order.OrderType, order.GuestCount, server, StoreTime.ToLocal(now, zone), []);
    }

    private async Task<DateTimeOffset> DayStartAsync(Actor actor, DateTimeOffset now, CancellationToken ct)
    {
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);
        return StoreTime.Bounds(StoreTime.Day(now, zone), zone).From;
    }

    private async Task<Dictionary<Guid, string>> PeopleAsync(Actor actor, CancellationToken ct) =>
        (await users.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id, u => u.DisplayName);

    /// <summary>New orders need the Carinderia module.</summary>
    private async Task<FoodSettings> RequireCarinderiaAsync(Actor actor, CancellationToken ct) =>
        (await licences.ModulesAsync(foodSettings, actor.TenantId, ct)).Food
            ? await SettingsForOrdersAsync(actor, ct)
            : throw new ValidationException("Carinderia is off for this branch. Turn it on in App settings › What does this branch sell?");

    /// <summary>An order that is already open can always be finished, also after the module was switched off.</summary>
    private async Task<FoodSettings> SettingsForOrdersAsync(Actor actor, CancellationToken ct) =>
        (await foodSettings.GetAsync(actor.TenantId, ct)) with { Enabled = true };

    private async Task<OpenOrder> LoadAsync(Actor actor, Guid orderId, CancellationToken ct)
    {
        var order = await orders.GetAsync(orderId, ct);
        if (order is null || order.TenantId != actor.TenantId || order.BranchId != actor.BranchId || order.DeviceId != actor.DeviceId)
        {
            throw new ValidationException("Order not found.");
        }

        return order.IsOpen ? order : throw new ValidationException($"Order {order.Label} is already {order.Status.ToString().ToLowerInvariant()}.");
    }

    private static OpenOrderView View(OpenOrder order, FoodSettings food)
    {
        var data = Read(order);
        return new OpenOrderView(order.Id, order.Number, order.Name, order.Label, order.OrderType, order.GuestCount, order.OpenedAt, order.RowVersion,
            ToCart(data, order.OrderType), data.Lines.Count(l => l.IsLive && !l.IsSent), food.KitchenTickets, data.BillPrints, data.PaymentList);
    }

    internal static OrderData Read(OpenOrder order) =>
        JsonSerializer.Deserialize<OrderData>(order.LinesJson, Json) ?? throw new InvalidOperationException("Corrupt open order.");

    private static object Payload(OpenOrder o, OrderData data) => new
    {
        o.Id,
        o.TenantId,
        o.BranchId,
        o.DeviceId,
        o.Number,
        o.Name,
        OrderType = o.OrderType.ToString(),
        o.GuestCount,
        o.OpenedBy,
        o.OpenedAt,
        o.UpdatedBy,
        o.UpdatedAt,
        Status = o.Status.ToString(),
        o.SaleId,
        o.ClosedAt,
        o.CloseReason,
        o.Code,
        KitchenStatus = o.KitchenStatus.ToString(),
        o.LateMinutes,
        Lines = data.Lines,
    };

    private static string Reason(string? reason)
    {
        var r = Clean(reason) ?? throw new ValidationException("Give the reason.");
        return r.Length <= OpenOrder.ReasonMaxLength ? r : throw new ValidationException($"The reason is at most {OpenOrder.ReasonMaxLength} letters.");
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static T Rule<T>(Func<T> create)
    {
        try
        {
            return create();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }

    private static void Rule(Action change)
    {
        try
        {
            change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }
}
