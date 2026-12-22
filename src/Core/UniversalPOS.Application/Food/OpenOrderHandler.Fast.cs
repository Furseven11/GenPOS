using System.Text.Json;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Food;

/// <summary>What a fast order needs, worked out before the checkout's unit of work starts.</summary>
internal sealed record FastOrderPlan(string? Name, OrderType OrderType, IReadOnlyList<OrderLineData> Lines, IReadOnlySet<Guid> MealParts, OrderData Data,
    FastFoodSettings Settings, Func<Guid, (Guid? Id, string Name)> Station, PaperWidth Width);

internal sealed record FastOrderNumber(int Number, string Code);

/// <summary>An order on the ready list.</summary>
/// <param name="Items">"2 x Cheeseburger (Medium) - Burger meal", its parts and extras behind it.</param>
/// <param name="Minutes">Since it was paid; for ready and claimed orders how long it took to get ready.</param>
public sealed record ReadyOrderRow(Guid Id, string Code, string? Name, OrderType OrderType, KitchenStatus Status, IReadOnlyList<string> Items,
    DateTimeOffset OrderedAt, int Minutes, bool IsLate);

/// <param name="Claimed">Only the last ones, newest first.</param>
public sealed record ReadyList(IReadOnlyList<ReadyOrderRow> Preparing, IReadOnlyList<ReadyOrderRow> Ready, IReadOnlyList<ReadyOrderRow> Claimed)
{
    public int Waiting => Preparing.Count + Ready.Count;
}

/// <summary>
/// Fast orders (docs/SPRINT-12.md §2 and 4): paid first, then made. The checkout writes the sale, the order and its kitchen
/// tickets in one transaction; the ready list moves the order to Ready and Claimed.
/// </summary>
public sealed partial class OpenOrderHandler
{
    /// <summary>How long back the ready list looks (an order left over from yesterday is not on it).</summary>
    public static readonly TimeSpan ReadyListSpan = TimeSpan.FromHours(12);

    public static readonly TimeSpan ClaimedSpan = TimeSpan.FromHours(1);
    public const int MaxClaimedShown = 20;

    /// <summary>Order numbers on the kitchen ticket leave out the unit when it is this one (each line says its size in the name).</summary>
    private const string ServingUnit = "ORDER";

    // ---- Order number ----
    /// <summary>This device's letter: as set, else B on a device that joined an account that already had one, else A.</summary>
    public async Task<string> LetterAsync(CancellationToken cancellationToken = default) =>
        await appSettings.GetAsync(AppSettingKeys.OrderLetter, cancellationToken) is { Length: > 0 } letter ? letter
            : await appSettings.GetAsync(AppSettingKeys.JoinedExistingAccount, cancellationToken) == "true" ? "B" : "A";

    public async Task SetLetterAsync(string letter, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.FoodSettingsEdit, approvalId, cancellationToken);
        var l = Clean(letter)?.ToUpperInvariant();
        if (l is not { Length: 1 } || l[0] is < 'A' or > 'Z')
        {
            throw new ValidationException("The order letter is one letter, A to Z.");
        }

        var before = await LetterAsync(cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await appSettings.SetAsync(AppSettingKeys.OrderLetter, l, ct);
            await auditLog.AppendAsync(new AuditEntry("settings.order_letter", "device", actor.DeviceId, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, AuditJson.Of(new { letter = before }), AuditJson.Of(new { letter = l, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    /// <summary>The number the next fast order gets, for the order screen.</summary>
    public async Task<string> NextCodeAsync(CancellationToken cancellationToken = default) =>
        (await NextFastNumberAsync(authorization.RequireSignedIn(), clock.UtcNow, cancellationToken)).Code;

    /// <summary>The next number of the day, shared with this device's Carinderia orders.</summary>
    internal async Task<FastOrderNumber> NextFastNumberAsync(Actor actor, DateTimeOffset now, CancellationToken ct)
    {
        var number = await orders.LastNumberAsync(actor.DeviceId, await DayStartAsync(actor, now, ct), ct) + 1;
        return new FastOrderNumber(number, $"{await LetterAsync(ct)}{number}");
    }

    // ---- Checkout ----
    internal async Task<FastOrderPlan> PrepareFastAsync(Actor actor, CartInput cart, PricedCart priced, PaperWidth width, CancellationToken ct)
    {
        var settings = await pricer.FastSettingsAsync(actor.TenantId, ct);
        var now = clock.UtcNow;
        var lineIds = priced.Lines.Select(_ => ids.NewId()).ToList();
        var lines = priced.Lines.Select((l, i) => new OrderLineData(lineIds[i], l.ProductId, l.UnitId, l.Quantity,
            l.MealName is null ? l.Name : $"{l.Name} - {l.MealName}", l.IsMenuItem ? ServingUnit : l.UnitCode, l.Note,
            l.AddOnOf is { } p ? lineIds[p] : null, cart.Lines[i].AddOnGroupId, null, 0, false, null, now, null, 0, actor.UserId, now, l.Quantity)).ToList();
        var food = await SettingsForOrdersAsync(actor, ct);
        var station = await StationResolverAsync(actor, food, lines.Select(l => l.ProductId), ct);
        var name = Clean(cart.CustomerName);
        return new FastOrderPlan(name is { Length: > OpenOrder.NameMaxLength } ? name[..OpenOrder.NameMaxLength] : name, cart.OrderType, lines,
            priced.Lines.Where(l => l.IsMealPart).Select(l => lineIds[l.Index]).ToHashSet(),
            new OrderData(lines, cart.PriceMode, CustomerName: name, CustomerId: cart.CustomerId, ChannelId: cart.ChannelId, ChannelOrderId: Clean(cart.ChannelOrderId)),
            settings, station, width);
    }

    /// <summary>Writes the paid order and its kitchen tickets inside the checkout's unit of work; returns the tickets to print.</summary>
    internal async Task<IReadOnlyList<KitchenTicketPrint>> AddFastAsync(Actor actor, FastOrderPlan plan, FastOrderNumber number, Sale sale, CancellationToken ct)
    {
        var now = sale.OccurredAt;
        var ticketNumber = plan.Settings.PrintKitchenTickets
            ? await tickets.LastNumberAsync(actor.DeviceId, await DayStartAsync(actor, now, ct), ct) + 1
            : (int?)null;
        var data = plan.Data with
        {
            Lines = plan.Lines.Select(l => l with { TicketNumber = ticketNumber }).ToList(),
            Payments = [new OrderPayment(sale.Id, sale.Number, sale.InvoiceNumber, sale.Total.Amount, now)],
        };
        var order = Rule(() => OpenOrder.PaidFirst(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number.Number, number.Code,
            plan.Name, plan.OrderType, JsonSerializer.Serialize(data, Json), sale.Id, plan.Settings.LateMinutes, now));
        orders.Add(order);
        await outbox.EnqueueAsync(OpenOrderEvents.Closed, "open_order", order.Id, Payload(order, data), ct);
        if (ticketNumber is not { } ticket)
        {
            return [];
        }

        // A meal's drink goes to the drinks station; extras ("no onion", "extra cheese") stay with their item.
        var byId = data.Lines.ToDictionary(l => l.Id);
        var context = await TicketContextAsync(actor, order, now, ct);
        var all = byId.Keys.ToHashSet();
        var prints = new List<KitchenTicketPrint>();
        foreach (var g in data.Lines.GroupBy(l => plan.Station((plan.MealParts.Contains(l.Id) ? l : RootOf(l, byId)).ProductId)))
        {
            var here = g.ToList();
            var items = TicketLines(here, byId, all, l => l.Quantity);
            await AddTicketAsync(actor, order, ticket, KitchenTicketKind.Order, g.Key, items, null, now, ct);
            prints.Add(new KitchenTicketPrint(g.Key.Id, g.Key.Name, KitchenTicketBuilder.Build(context with
            {
                StationName = g.Key.Name,
                TicketNumber = ticket,
                Lines = items,
            }, plan.Width)));
        }

        return prints;
    }

    /// <summary>The sale was voided: its order leaves the ready list, unless it was already handed over.</summary>
    internal async Task StopForSaleAsync(Actor actor, Sale sale, CancellationToken ct)
    {
        if (sale.OrderCode is null || await orders.GetBySaleAsync(sale.Id, ct) is not { } order || !order.StopKitchen(actor.UserId, clock.UtcNow))
        {
            return;
        }

        await KitchenEventAsync(order, ct);
    }

    // ---- Ready list ----
    public async Task<ReadyList> ReadyListAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var now = clock.UtcNow;
        var list = (await orders.ListFastAsync(actor.DeviceId, now - ReadyListSpan, cancellationToken))
            .Where(o => o.TenantId == actor.TenantId && o.BranchId == actor.BranchId).ToList();
        IReadOnlyList<ReadyOrderRow> Rows(IEnumerable<OpenOrder> from) => from.Select(o => Row(o, now)).ToList();
        return new ReadyList(Rows(list.Where(o => o.KitchenStatus == KitchenStatus.Preparing)),
            Rows(list.Where(o => o.KitchenStatus == KitchenStatus.Ready).OrderBy(o => o.ReadyAt)),
            Rows(list.Where(o => o.KitchenStatus == KitchenStatus.Claimed && o.ClaimedAt >= now - ClaimedSpan).OrderByDescending(o => o.ClaimedAt).Take(MaxClaimedShown)));
    }

    public Task MarkReadyAsync(Guid orderId, CancellationToken cancellationToken = default) => MoveAsync(orderId, (o, u, at) => o.MarkReady(u, at), cancellationToken);

    public Task MarkClaimedAsync(Guid orderId, CancellationToken cancellationToken = default) => MoveAsync(orderId, (o, u, at) => o.MarkClaimed(u, at), cancellationToken);

    /// <summary>One step back, for a wrong tap.</summary>
    public Task UndoReadyAsync(Guid orderId, CancellationToken cancellationToken = default) => MoveAsync(orderId, (o, u, at) => o.UndoKitchen(u, at), cancellationToken);

    /// <summary>The kitchen tickets of a fast order again (paper ran out, ticket lost), marked "printed again".</summary>
    public async Task<IReadOnlyList<KitchenTicketPrint>> TicketsAgainAsync(Guid orderId, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var order = await LoadFastAsync(actor, orderId, cancellationToken);
        var saved = await tickets.ListForOrderAsync(order.Id, cancellationToken);
        if (saved.Count == 0)
        {
            throw new ValidationException($"Order {order.Label} has no kitchen ticket (they were switched off).");
        }

        var context = await TicketContextAsync(actor, order, order.OpenedAt, cancellationToken) with { Reprint = true };
        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(new AuditEntry("food.ticket.reprinted", "open_order", order.Id, actor.TenantId,
            actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(new { order = order.Label })), ct), cancellationToken);
        return saved.Select(t => new KitchenTicketPrint(t.StationId, t.StationName, KitchenTicketBuilder.Build(context with
        {
            StationName = t.StationName,
            TicketNumber = t.Number,
            Lines = JsonSerializer.Deserialize<List<KitchenTicketLine>>(t.LinesJson, Json) ?? [],
        }, width))).ToList();
    }

    private async Task MoveAsync(Guid orderId, Action<OpenOrder, Guid, DateTimeOffset> move, CancellationToken cancellationToken)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var order = await LoadFastAsync(actor, orderId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            Rule(() => move(order, actor.UserId, clock.UtcNow));
            await KitchenEventAsync(order, ct);
        }, cancellationToken);
    }

    private async Task<OpenOrder> LoadFastAsync(Actor actor, Guid orderId, CancellationToken ct) =>
        await orders.GetAsync(orderId, ct) is { Code: not null } o && o.TenantId == actor.TenantId && o.BranchId == actor.BranchId && o.DeviceId == actor.DeviceId
            ? o
            : throw new ValidationException("Order not found.");

    private Task KitchenEventAsync(OpenOrder o, CancellationToken ct) => outbox.EnqueueAsync(OpenOrderEvents.Kitchen, "open_order", o.Id, new
    {
        o.Id,
        o.TenantId,
        o.BranchId,
        o.DeviceId,
        o.Code,
        o.SaleId,
        KitchenStatus = o.KitchenStatus.ToString(),
        o.OpenedAt,
        o.ReadyAt,
        o.ClaimedAt,
        o.LateMinutes,
        o.UpdatedBy,
        o.UpdatedAt,
    }, ct);

    private static ReadyOrderRow Row(OpenOrder o, DateTimeOffset now)
    {
        var lines = Read(o).Lines;
        var items = lines.Where(l => l.AddOnOfId is null).Select(l =>
        {
            var with = lines.Where(a => a.AddOnOfId == l.Id).Select(a => a.Name).Concat(l.Note is null ? [] : [l.Note]).ToList();
            return $"{l.Quantity:0.###} x {l.Name}{(with.Count == 0 ? string.Empty : $" ({string.Join(", ", with)})")}";
        }).ToList();
        return new ReadyOrderRow(o.Id, o.Code!, o.Name, o.OrderType, o.KitchenStatus, items, o.OpenedAt,
            Math.Max(0, (int)((o.ReadyAt ?? now) - o.OpenedAt).TotalMinutes), o.IsLate(now));
    }
}
