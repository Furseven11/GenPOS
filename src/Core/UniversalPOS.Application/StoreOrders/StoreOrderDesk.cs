using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Contracts.StoreOrders;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.StoreOrders;

/// <summary>
/// The staff's side of QR orders (docs/SPRINT-48.md) on the counter that gets them: see new ones, accept and hold, say what is not available, and open a held
/// one in the cart when the customer is here. The checkout closes an order when it is paid.
/// </summary>
public sealed class StoreOrderDesk(
    IAuthorizationService authorization,
    DeviceContextReader device,
    StoreHolds holds,
    IStoreOrderRepository orders,
    IStockRepository stock,
    IUnitRepository units,
    IProductRepository products,
    IBranchRepository branches,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock,
    StoreOrderSignal signal)
{
    /// <summary>A pause ends by itself after this long, so nobody forgets it.</summary>
    public static readonly TimeSpan PauseTime = TimeSpan.FromMinutes(30);

    /// <summary>The name and number go this long after an order ended, well inside the 24 hours the customer was told, as counters are off at night.</summary>
    public static readonly TimeSpan NamesKeptFor = TimeSpan.FromHours(2);

    /// <summary>What is left of an ended order is deleted after this long.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    /// <summary>True when this device gets the branch's orders, or still has some.</summary>
    public async Task<bool> IsCounterAsync(CancellationToken cancellationToken = default) =>
        await device.GetAsync(cancellationToken) is { } d
        && ((await holds.StateAsync(cancellationToken))?.IsOrderingCounter(d.DeviceId) == true || (await orders.ListOpenAsync(d.DeviceId, cancellationToken)).Count > 0);

    public async Task<StoreOrderDeskState> OpenOrdersAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var (now, zone) = (clock.UtcNow, await ZoneAsync(actor, cancellationToken));
        var state = await holds.StateAsync(cancellationToken);
        var open = (await orders.ListOpenAsync(actor.DeviceId, cancellationToken)).Where(o => o.TenantId == actor.TenantId && (o.Status == StoreOrderStatus.New ? o.AnswerBy : o.HeldUntil) > now).ToList();
        return new StoreOrderDeskState(state?.IsOrderingCounter(actor.DeviceId) == true, state?.PausedUntil > now ? Time(state.PausedUntil.Value, zone) : null,
            open.Where(o => o.Status == StoreOrderStatus.New).OrderBy(o => o.PlacedAt).Select(o => Row(o, now, zone)).ToList(),
            open.Where(o => o.Status == StoreOrderStatus.Held).OrderBy(o => o.PickUpAt).ThenBy(o => o.Number).Select(o => Row(o, now, zone)).ToList());
    }

    public async Task<IReadOnlyList<StoreOrderRow>> FinishedTodayAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var (now, zone) = (clock.UtcNow, await ZoneAsync(actor, cancellationToken));
        return (await orders.ListClosedSinceAsync(actor.DeviceId, StoreTime.Bounds(StoreTime.Day(now, zone), zone).From, cancellationToken))
            .Where(o => o.TenantId == actor.TenantId).OrderByDescending(o => o.ClosedAt).Select(o => Row(o, now, zone)).ToList();
    }

    public async Task<StoreOrderDetails> GetAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var order = await LoadAsync(actor, orderId, cancellationToken);
        var (now, zone) = (clock.UtcNow, await ZoneAsync(actor, cancellationToken));
        var until = order.HeldUntil ?? HoldUntil(order, (await holds.StateAsync(cancellationToken))?.Rules, now);
        return new StoreOrderDetails(Row(order, now, zone), order.Mobile, order.Poster, Time(until, zone), await LinesAsync(actor, order, cancellationToken));
    }

    /// <summary>A small printed list to gather the items with. No name and no number on it: paper lies around.</summary>
    public async Task<ReceiptDocument> PickListAsync(Guid orderId, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var order = await GetAsync(orderId, cancellationToken);
        List<ReceiptLine> lines =
        [
            new ReceiptTextLine($"QR ORDER {order.Row.Code}", ReceiptAlignment.Center, Bold: true, DoubleSize: true),
            new ReceiptTextLine(order.Row.PickUp, ReceiptAlignment.Center, Bold: true),
            new ReceiptTextLine(order.Row.Note, ReceiptAlignment.Center),
            new ReceiptSeparatorLine('='),
            .. order.Lines.Select(l => new ReceiptTextLine($"[ ] {l.Quantity} x {l.Name}", Bold: true)),
            new ReceiptSeparatorLine(),
            new ReceiptColumnsLine($"{order.Row.ItemCount} item{(order.Row.ItemCount == 1 ? string.Empty : "s")}", order.Row.Total.ToString("#,##0.00", CultureInfo.InvariantCulture)),
            new ReceiptTextLine("PICKING LIST - NOT AN INVOICE", ReceiptAlignment.Center),
            new ReceiptFeedLine(2),
        ];
        return new ReceiptDocument(width, lines);
    }

    /// <summary>Holds the items until some time after the pick-up. The server and the other counters hear of it at once, or as soon as there is internet.</summary>
    public async Task AcceptAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var rules = (await holds.StateAsync(cancellationToken))?.Rules;
        await ChangeAsync(actor, orderId, "storeorder.accepted", (o, now) => o.Accept(actor.UserId, HoldUntil(o, rules, now), now), cancellationToken);
        signal.RaiseHolds();
    }

    /// <param name="lines">Numbers of the lines the store doesn't have; all of them = the whole order.</param>
    public async Task RefuseAsync(Guid orderId, IReadOnlyCollection<int> lines, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        await ChangeAsync(actor, orderId, "storeorder.not_available", (o, now) => o.Refuse(lines, actor.UserId, now), cancellationToken);
        signal.RaiseOrders();
    }

    public async Task ReleaseAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        await ChangeAsync(actor, orderId, "storeorder.released", (o, now) => o.Release(actor.UserId, now), cancellationToken);
        signal.RaiseHolds();
    }

    /// <summary>The items as a cart. The till prices them again; the order stays held until it is paid.</summary>
    /// <param name="Title">For the screen only: the customer's name never goes on the sale.</param>
    public async Task<(CartInput Cart, string Title, decimal Total)> OpenInCartAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var order = await LoadAsync(actor, orderId, cancellationToken);
        if (order.Status != StoreOrderStatus.Held)
        {
            throw new ValidationException($"Order {order.Code} is not held any more.");
        }

        return (new CartInput(PriceMode.Auto, order.Lines.Select(l => new CartLineInput(l.ProductId, l.UnitId, l.Quantity)).ToList(), StoreOrderId: order.Id),
            order.Name is null ? $"Order {order.Code}" : $"Order {order.Code} · {order.Name}", order.Total.Amount);
    }

    /// <summary>No new orders for half an hour, or again from now. Orders on the list stay.</summary>
    public async Task SetPausedAsync(bool paused, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var state = await holds.StateAsync(ct) ?? throw new ValidationException("This counter does not get QR orders.");
            await holds.SaveAsync(state with { PausedUntil = paused ? clock.UtcNow + PauseTime : null }, ct);
            await auditLog.AppendAsync(new AuditEntry(paused ? "storeorder.paused" : "storeorder.resumed", "device", actor.DeviceId, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, null), ct);
        }, cancellationToken);
        signal.RaiseSettings();
    }

    // ---- Work that nobody has to start ----
    /// <summary>Ends what is late, forgets customers, and deletes old orders. Nobody has to be signed in.</summary>
    public async Task TidyAsync(CancellationToken cancellationToken = default)
    {
        if (await device.GetAsync(cancellationToken) is not { } d)
        {
            return;
        }

        var now = clock.UtcNow;
        if ((await orders.ListOpenAsync(d.DeviceId, cancellationToken)).All(o => (o.Status == StoreOrderStatus.New ? o.AnswerBy : o.HeldUntil) > now)
            && (await orders.ListToForgetAsync(d.DeviceId, now - NamesKeptFor, cancellationToken)).Count == 0)
        {
            return;
        }

        var ended = 0;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            ended = (await orders.ListOpenAsync(d.DeviceId, ct)).Count(o => o.EndIfLate(now));
            foreach (var order in await orders.ListToForgetAsync(d.DeviceId, now - NamesKeptFor, ct))
            {
                order.Forget(now);
            }

            await orders.RemoveClosedBeforeAsync(d.DeviceId, now - KeptFor, ct);
        }, cancellationToken);
        if (ended > 0)
        {
            signal.RaiseHolds();
        }
    }

    /// <summary>What the server has to know: everything this counter's orders hold now, and whether it takes new ones.</summary>
    public async Task<(bool IsCounter, bool Paused, IReadOnlyList<StoreHoldDto> Holds)> ForServerAsync(CancellationToken cancellationToken = default)
    {
        if (await device.GetAsync(cancellationToken) is not { } d)
        {
            return (false, false, []);
        }

        var (now, state) = (clock.UtcNow, await holds.StateAsync(cancellationToken));
        var open = await orders.ListOpenAsync(d.DeviceId, cancellationToken);
        return (state?.IsOrderingCounter(d.DeviceId) == true || open.Count > 0, state?.PausedUntil > now, await holds.OwnAsync(d.DeviceId, now, cancellationToken));
    }

    // ---- How ----
    private async Task ChangeAsync(Actor actor, Guid orderId, string what, Action<StoreOrder, DateTimeOffset> change, CancellationToken cancellationToken) =>
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var order = await LoadAsync(actor, orderId, ct);
            try
            {
                change(order, clock.UtcNow);
            }
            catch (DomainException ex)
            {
                throw new ValidationException(ex.Message, ex);
            }

            await auditLog.AppendAsync(new AuditEntry(what, "store_order", order.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null,
                AuditJson.Of(new { order = order.Code, total = order.Total.Amount, order.HeldUntil })), ct);
        }, cancellationToken);

    private async Task<StoreOrder> LoadAsync(Actor actor, Guid orderId, CancellationToken ct) =>
        await orders.GetAsync(orderId, ct) is { } order && order.TenantId == actor.TenantId && order.DeviceId == actor.DeviceId ? order : throw new ValidationException("This order is no longer on the list.");

    private static DateTimeOffset HoldUntil(StoreOrder order, StoreOrderRulesDto? rules, DateTimeOffset now) =>
        (order.PickUpAt > now ? order.PickUpAt : now).AddMinutes(rules?.HoldMinutes ?? StoreOrderSettings.Default.HoldMinutes);

    private async Task<IReadOnlyList<StoreOrderDeskLine>> LinesAsync(Actor actor, StoreOrder order, CancellationToken ct)
    {
        var lines = order.Lines;
        var places = lines.Where(l => l.Counted).GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.First().Area);
        var balances = await stock.ListAtAsync(actor.BranchId, places, ct);
        var held = await holds.ReadAsync(actor.DeviceId, order.Id, ct);
        var codes = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id, u => u.Label);
        var bases = (await products.ListByIdsAsync(places.Keys.ToList(), ct)).ToDictionary(p => p.Id, p => codes.GetValueOrDefault(p.BaseUnitId));
        return lines.Select((l, i) =>
        {
            var (text, isShort) = (string.Empty, false);
            if (order.Status == StoreOrderStatus.Held)
            {
                text = l.Counted ? "set aside" : "not counted";
            }
            else if (order.Status == StoreOrderStatus.NotAvailable)
            {
                (text, isShort) = l.Available ? ("available", false) : ("not available", true);
            }
            else if (order.Status == StoreOrderStatus.New)
            {
                // An item the store never counted is not "0 left".
                if (l.Counted && balances.TryGetValue(l.ProductId, out var b))
                {
                    var left = Math.Max(0m, b.OnHand.Value - held.GetValueOrDefault((l.ProductId, l.Area)));
                    isShort = left < lines.Where(x => x.ProductId == l.ProductId).Sum(x => x.InBase);
                    text = $"{(isShort ? "only " : string.Empty)}{left.ToString("#,##0.###", CultureInfo.InvariantCulture)} {bases.GetValueOrDefault(l.ProductId)} left";
                }
                else
                {
                    text = "not counted";
                }
            }

            return new StoreOrderDeskLine(i, l.ProductId, l.Name, l.Photo, $"{l.Quantity} × {Pesos(l.Price)}", l.Amount, l.Quantity, text, isShort);
        }).ToList();
    }

    private static StoreOrderRow Row(StoreOrder o, DateTimeOffset now, TimeZoneInfo zone) => new(o.Id, o.Code, o.Name ?? "Name deleted", o.Status, o.ItemCount, o.Total.Amount,
        $"Pick-up {Time(o.PickUpAt, zone)}", o.Status switch
        {
            StoreOrderStatus.New => (int)(now - o.PlacedAt).TotalMinutes is > 0 and var ago ? $"Sent {ago} minute{(ago == 1 ? string.Empty : "s")} ago" : "Sent just now",
            StoreOrderStatus.Held => $"Held until {Time(o.HeldUntil!.Value, zone)}",
            StoreOrderStatus.Paid => $"Paid {Time(o.ClosedAt!.Value, zone)}",
            StoreOrderStatus.NotAvailable => "Not available",
            StoreOrderStatus.Cancelled => "Cancelled by the customer",
            StoreOrderStatus.Expired => "Nobody answered in time",
            StoreOrderStatus.NotCollected => "Not picked up",
            _ => "No longer held",
        }, o.Mobile is not null);

    private async Task<TimeZoneInfo> ZoneAsync(Actor actor, CancellationToken ct) => StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);

    private static string Time(DateTimeOffset at, TimeZoneInfo zone) => StoreTime.ToLocal(at, zone).ToString("h:mm tt", CultureInfo.InvariantCulture);

    private static string Pesos(decimal amount) => "₱" + amount.ToString("#,##0.00", CultureInfo.InvariantCulture);
}
