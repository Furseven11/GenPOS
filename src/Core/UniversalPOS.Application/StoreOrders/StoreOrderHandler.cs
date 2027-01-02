using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.StoreOrders;

/// <summary>
/// What a customer's phone may do at the counter that gets the branch's QR orders (docs/SPRINT-48.md). Nobody is signed in for it, so it works while the
/// till is locked. The business, branch and device are always this counter's own. An order added here is only a request: no series number, no stock held.
/// </summary>
internal sealed class StoreOrderHandler(
    DeviceContextReader device,
    DeviceAccessState access,
    Licensing.LicenceGate licences,
    StoreOrderCatalog catalog,
    StoreHolds holds,
    CartPricer pricer,
    IStoreOrderRepository orders,
    ITenantRepository tenants,
    IBranchRepository branches,
    IUnitOfWork unitOfWork,
    IIdGenerator ids,
    IClock clock,
    StoreOrderSignal signal) : IStoreOrderCounter
{
    public const int MaxLines = 30;
    public const int MaxQuantity = 50;
    public const int MaxUnansweredPerPhone = 2;

    public async Task<StoreMenu> MenuAsync(CancellationToken cancellationToken = default) => await catalog.MenuAsync((await OpenAsync(cancellationToken)).Actor, cancellationToken);

    public async Task<StoreChecked> CheckAsync(StoreCart cart, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cart);
        var open = await OpenAsync(cancellationToken);
        return (await PriceAsync(open.Actor, cart.Lines, cancellationToken)).Checked;
    }

    public async Task<(string Code, string Link)> SubmitAsync(StoreOrderRequest request, string poster, string phone, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty || string.IsNullOrEmpty(phone))
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Invalid, "Refresh the page and send the order again.");
        }

        var open = await OpenAsync(cancellationToken);
        var (actor, rules) = (open.Actor, open.Rules);

        // The answer got lost and the customer tapped again: same order, same link, also when prices changed meanwhile.
        if (await SentBeforeAsync(actor.DeviceId, request.RequestId, phone, cancellationToken) is { } already)
        {
            return already;
        }

        var name = Clean(request.Name, StoreOrder.NameMaxLength) ?? throw new StoreOrderRefusedException(StoreOrderRefusal.Invalid, "Type your name, so the store can call you.");
        var mobile = Clean(request.Mobile, StoreOrder.MobileMaxLength);
        if (mobile is not null && (mobile.Any(c => !char.IsAsciiDigit(c) && c is not ('+' or '-' or ' ' or '(' or ')')) || mobile.Count(char.IsAsciiDigit) < 7))
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Invalid, "The mobile number is not complete. You can also leave it empty.");
        }

        var now = clock.UtcNow;
        if (!StoreOrderHours.PickUpTimes(rules.OpensAt, rules.ClosesAt, StoreOrderHours.Now(open.TimeZone, now)).Contains(request.PickUpAt))
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Invalid, "That pick-up time has passed. Choose another one.");
        }

        var (@checked, lines) = await PriceAsync(actor, request.Lines, cancellationToken);
        if (@checked.Lines.Any(l => l.State != "ok") || @checked.Total != request.Total)
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Changed);
        }

        var zone = StoreTime.Zone(open.TimeZone);
        var today = StoreTime.Bounds(StoreTime.Day(now, zone), zone).From;
        (string Code, string Link) result = default;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (await SentBeforeAsync(actor.DeviceId, request.RequestId, phone, ct) is { } twin) // two taps at the same moment
            {
                result = twin;
                return;
            }

            var waiting = (await orders.ListOpenAsync(actor.DeviceId, ct)).Where(o => o.Status == StoreOrderStatus.New && o.AnswerBy > now).ToList();
            if (waiting.Count(o => o.Phone == phone) >= MaxUnansweredPerPhone)
            {
                throw new StoreOrderRefusedException(StoreOrderRefusal.Mine);
            }

            if (waiting.Count >= rules.MaxWaiting)
            {
                throw new StoreOrderRefusedException(StoreOrderRefusal.Busy);
            }

            var number = await orders.LastNumberAsync(actor.DeviceId, today, ct) + 1;
            var order = new StoreOrder(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, request.RequestId, number, OrderLinkCode.New(), phone, poster, name, mobile,
                lines, new Money(@checked.Total), StoreOrderHours.Today(open.TimeZone, now, request.PickUpAt), now.AddMinutes(rules.AnswerMinutes), now);
            orders.Add(order);
            result = (order.Code, order.Link);
        }, cancellationToken);
        signal.RaiseOrders();
        return result;
    }

    public async Task<StoreOrderView> StatusAsync(string link, string phone, CancellationToken cancellationToken = default)
    {
        var here = await device.GetRequiredAsync(cancellationToken);
        var order = await FindAsync(here.DeviceId, link, cancellationToken);
        if (order.Status == StoreOrderStatus.Paid)
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Done);
        }

        var now = clock.UtcNow;
        var branch = await branches.GetAsync(here.BranchId, cancellationToken);
        var answer = (await holds.StateAsync(cancellationToken))?.Rules.AnswerMinutes ?? (int)(order.AnswerBy - order.PlacedAt).TotalMinutes;
        var state = order.Status switch
        {
            StoreOrderStatus.New => order.AnswerBy <= now ? "expired" : "sent",
            StoreOrderStatus.Held => order.HeldUntil <= now ? "notCollected" : "accepted",
            StoreOrderStatus.NotAvailable => "notAvailable",
            StoreOrderStatus.Cancelled => "cancelled",
            StoreOrderStatus.Expired => "expired",
            StoreOrderStatus.NotCollected => "notCollected",
            _ => "released",
        };
        return new StoreOrderView((await tenants.GetAsync(here.TenantId, cancellationToken))?.Name ?? "The store", order.Code, state, branch?.Name ?? string.Empty, branch?.Address,
            StoreOrderHours.Now(branch?.TimeZone, order.PickUpAt), order.HeldUntil is { } until ? StoreOrderHours.Now(branch?.TimeZone, until) : null, answer, order.Total.Amount,
            order.ItemCount, state is "sent" or "accepted" && order.CanCancel(phone),
            order.Lines.Select(l => new StoreOrderViewItem(StoreOrderCatalog.KeyOf(l.ProductId, l.UnitId), l.Name, l.Quantity, l.Price, l.Amount, l.Photo, l.Available)).ToList());
    }

    public async Task CancelAsync(string link, string phone, CancellationToken cancellationToken = default)
    {
        var here = await device.GetRequiredAsync(cancellationToken);
        var held = false;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var order = await FindAsync(here.DeviceId, link, ct);
            if (!order.CanCancel(phone))
            {
                throw new StoreOrderRefusedException(StoreOrderRefusal.Invalid, "This order can't be cancelled here. Call the store or tell the cashier.");
            }

            held = order.Status == StoreOrderStatus.Held;
            order.Cancel(clock.UtcNow);
        }, cancellationToken);
        if (held)
        {
            signal.RaiseHolds();
        }
        else
        {
            signal.RaiseOrders();
        }
    }

    // ---- How ----
    private sealed record Open(Actor Actor, Contracts.StoreOrders.StoreOrderRulesDto Rules, string? TimeZone);

    /// <summary>This counter with nobody signed in, when it takes QR orders now.</summary>
    private async Task<Open> OpenAsync(CancellationToken ct)
    {
        if (await device.GetAsync(ct) is not { } d || await holds.StateAsync(ct) is not { } state || !state.IsOrderingCounter(d.DeviceId) || state.PausedUntil > clock.UtcNow
            || await access.IsReadOnlyAsync(d.TenantId, ct) || !await catalog.IsStoreOnAsync(d.TenantId, ct))
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Closed);
        }

        var zone = (await branches.GetAsync(d.BranchId, ct))?.TimeZone;
        if (StoreOrderHours.PickUpTimes(state.Rules.OpensAt, state.Rules.ClosesAt, StoreOrderHours.Now(zone, clock.UtcNow)).Count == 0)
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Closed);
        }

        try
        {
            await licences.EnsureCanSellAsync(ct);
        }
        catch (ValidationException ex)
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Closed, null, ex); // the plan is the owner's matter, not the customer's
        }

        return new Open(new Actor(Guid.Empty, d.TenantId, d.BranchId, d.DeviceId, false), state.Rules, zone);
    }

    private async Task<(string Code, string Link)?> SentBeforeAsync(Guid deviceId, Guid requestId, string phone, CancellationToken ct) =>
        await orders.FindByRequestAsync(deviceId, requestId, ct) is not { } sent ? null
            : sent.Phone == phone ? (sent.Code, sent.Link) : throw new StoreOrderRefusedException(StoreOrderRefusal.Invalid, "Refresh the page and send the order again.");

    private async Task<StoreOrder> FindAsync(Guid deviceId, string link, CancellationToken ct) =>
        OrderLinkCode.IsOne(link) && await orders.FindByLinkAsync(deviceId, link, ct) is { } order ? order : throw new StoreOrderRefusedException(StoreOrderRefusal.Gone);

    /// <summary>Each line at this counter now, priced by the till itself: quantity prices count here too.</summary>
    private async Task<(StoreChecked Checked, IReadOnlyList<StoreOrderLine> Lines)> PriceAsync(Actor actor, IReadOnlyList<StoreCartLine>? wanted, CancellationToken ct)
    {
        if (wanted is not { Count: > 0 and <= MaxLines } || wanted.Any(l => l is null || l.Quantity is < 1 or > MaxQuantity || l.Key is not { Length: 65 })
            || wanted.DistinctBy(l => l.Key).Count() != wanted.Count)
        {
            throw new StoreOrderRefusedException(StoreOrderRefusal.Invalid, $"Order up to {MaxLines} different items and {MaxQuantity} of each.");
        }

        var products = wanted.Select(l => Guid.TryParseExact(l.Key![..32], "N", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
        var items = (await catalog.ItemsAsync(actor, products, null, ct)).ToDictionary(i => i.Key);

        // One product in two units takes from one stock.
        var left = items.Values.Where(i => i.Left is not null).GroupBy(i => i.ProductId).ToDictionary(g => g.Key, g => g.First().Left!.Value);
        var found = new List<(StoreCartLine Line, StoreCatalogItem? Item, string State)>();
        foreach (var line in wanted)
        {
            var item = items.GetValueOrDefault(line.Key!);
            var needs = item is null ? 0 : item.UnitInBase * line.Quantity;
            var state = item is null ? "gone" : item.SoldOut ? "soldOut" : left.TryGetValue(item.ProductId, out var have) && have < needs ? "few" : "ok";
            if (state == "ok" && left.ContainsKey(item!.ProductId))
            {
                left[item.ProductId] -= needs;
            }

            found.Add((line, item, state));
        }

        var good = found.Where(f => f.State == "ok").ToList();
        PricedCart? priced = null;
        if (good.Count > 0)
        {
            try
            {
                priced = (await pricer.PriceAsync(actor, new CartInput(PriceMode.Auto, good.Select(g => new CartLineInput(g.Item!.ProductId, g.Item.UnitId, g.Line.Quantity)).ToList()), ct)).Cart;
            }
            catch (ValidationException ex)
            {
                throw new StoreOrderRefusedException(StoreOrderRefusal.Closed, null, ex); // the till's own words are for the staff
            }
        }

        var lines = new List<StoreOrderLine>();
        var answer = new List<StoreCheckedLine>();
        foreach (var (line, item, state) in found)
        {
            var amount = 0m;
            if (state == "ok")
            {
                amount = priced!.Lines[lines.Count].Net;
                lines.Add(new StoreOrderLine(item!.ProductId, item.UnitId, item.Name, line.Quantity, item.UnitInBase * line.Quantity, item.Price, amount, item.Photo, item.Area, item.Counted));
            }

            answer.Add(new StoreCheckedLine(line.Key!, item?.Name, item?.Price ?? 0m, line.Quantity, item?.Photo, state, amount));
        }

        return (new StoreChecked(answer, priced?.Total ?? 0m), lines);
    }

    /// <summary>Without control characters and those that turn the direction of text, which could make a name look like something else.</summary>
    private static string? Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var clean = string.Join(' ', new string(text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned)).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > max)
        {
            clean = clean[..(char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max)].TrimEnd();
        }

        return clean.Length == 0 ? null : clean;
    }
}
