using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Food.SelfOrdering;

/// <summary>
/// What a customer's screen may do (docs/SPRINT-19.md §2): read the menu, price a cart, add an order. Nobody is signed in for these,
/// so they also work while the till is locked. The business, store and device are always this till's own, never from the request,
/// and every call needs the key of a paired kiosk or the secret of the store's QR code. An order added here is only a request: no series number, no stock, no total.
/// </summary>
public sealed class SelfOrderHandler(
    DeviceContextReader device,
    DeviceAccessState access,
    Licensing.LicenceGate licences,
    FastFoodHandler fastFood,
    CartPricer pricer,
    ISelfOrderRepository orders,
    IAppSettingsRepository appSettings,
    ITenantRepository tenants,
    IBranchRepository branches,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock,
    KioskPairing pairing,
    SelfOrderPace pace,
    SelfOrderSignal signal)
{
    public const int MaxLines = 30;
    public const int MaxQuantity = 20;
    public const int MaxItems = 60;
    public const int MaxWaiting = 60;
    public const int MaxWaitingPerKiosk = 20;

    /// <summary>All phones together, so that they never take the places of the kiosks.</summary>
    public const int MaxWaitingFromPhones = 30;

    /// <summary>Phones over the internet: someone far away must not fill the list of the people in the store.</summary>
    public const int MaxWaitingFromInternet = 15;
    public const int MaxKiosks = 10;

    /// <summary>Closed orders are deleted after this long: they may hold a customer's name and nothing needs them.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Counter = "Please order at the counter.";

    // ---- Settings of this till ----
    internal static async Task<SelfOrderTillSettings> ReadSettingsAsync(IAppSettingsRepository settings, CancellationToken ct) =>
        await settings.GetAsync(AppSettingKeys.SelfOrderTill, ct) is { Length: > 0 } json
            ? Usable(JsonSerializer.Deserialize<SelfOrderTillSettings>(json, Json) ?? SelfOrderTillSettings.Default)
            : SelfOrderTillSettings.Default;

    /// <summary>A kiosk without a key was added by a test version from before the encryption. It has to be added again.</summary>
    private static SelfOrderTillSettings Usable(SelfOrderTillSettings s) => s with { Kiosks = s.Kiosks.Where(k => k.Key is { Length: 64 }).ToList() };

    /// <summary>True when customers can order now: on, and not paused by the cashier.</summary>
    /// <param name="source">Null: in at least one way.</param>
    public async Task<bool> IsOpenAsync(SelfOrderSource? source = null, CancellationToken cancellationToken = default) =>
        await IsOnAsync(cancellationToken) && await ReadSettingsAsync(appSettings, cancellationToken) is var s && s.IsEnabled(source)
        && s.PauseEnd(clock.UtcNow) is null;

    public async Task<PhoneMenuSettings?> PhoneSettingsAsync(CancellationToken cancellationToken = default) =>
        (await ReadSettingsAsync(appSettings, cancellationToken)).Phones;

    /// <summary>True for the secret in the QR code of this store, while the menu on phones is on.</summary>
    public async Task<bool> IsPhoneTokenAsync(string token, CancellationToken cancellationToken = default) =>
        (await ReadSettingsAsync(appSettings, cancellationToken)).Phones is { Enabled: true, Token.Length: > 0 } phones
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(phones.Token), Encoding.UTF8.GetBytes(token));

    /// <summary>True when this till should answer kiosks or phones: switched on, with the fast food module on.</summary>
    public async Task<bool> IsOnAsync(CancellationToken cancellationToken = default) =>
        await device.GetAsync(cancellationToken) is { } d && (await ReadSettingsAsync(appSettings, cancellationToken)).AnyEnabled
        && (await pricer.ModulesAsync(d.TenantId, cancellationToken)).FastFood;

    // ---- Pairing ----
    /// <summary>A new kiosk with the code from the till. Returns its key, once.</summary>
    public async Task<PairKioskResult> PairAsync(string? code, string? name, CancellationToken cancellationToken = default)
    {
        await EnsureOpenAsync(SelfOrderSource.Kiosk, cancellationToken);
        if (pairing.Use(code) is not { } by)
        {
            throw new ValidationException("The code is not right or is too old. Get a new code on the counter.");
        }

        var clean = string.IsNullOrWhiteSpace(name) ? "Kiosk" : name.Trim();
        clean = clean.Length > SelfOrder.SourceNameMaxLength ? clean[..SelfOrder.SourceNameMaxLength] : clean;
        var kiosk = new PairedKiosk(ids.NewId(), clean, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), clock.UtcNow);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var before = await ReadSettingsAsync(appSettings, ct);
            if (before.Kiosks.Count >= MaxKiosks)
            {
                throw new ValidationException($"At most {MaxKiosks} kiosks. Remove one on the counter first.");
            }

            // Two kiosks with one name can't be told apart on the list, and the limit per kiosk goes by the name.
            for (var n = 2; before.Kiosks.Any(k => string.Equals(k.Name, kiosk.Name, StringComparison.OrdinalIgnoreCase)); n++)
            {
                var number = $" {n}";
                kiosk = kiosk with { Name = clean[..Math.Min(clean.Length, SelfOrder.SourceNameMaxLength - number.Length)] + number };
            }

            await appSettings.SetAsync(AppSettingKeys.SelfOrderTill, JsonSerializer.Serialize(before with { Kiosks = [.. before.Kiosks, kiosk] }, Json), ct);
            await auditLog.AppendAsync(new AuditEntry("selforder.kiosk.paired", "kiosk", kiosk.Id, by.TenantId, by.BranchId, by.DeviceId, by.UserId,
                null, AuditJson.Of(new { kiosk.Name })), ct);
        }, cancellationToken);
        signal.RaiseSettings();
        return new PairKioskResult(kiosk.Id, kiosk.Key, await StoreNameAsync(by.TenantId, cancellationToken));
    }

    /// <summary>The paired kiosk with this id, or null. The caller must still check that the request was made with its key.</summary>
    public async Task<PairedKiosk?> FindKioskAsync(Guid kioskId, CancellationToken cancellationToken = default) =>
        (await ReadSettingsAsync(appSettings, cancellationToken)).Kiosks.FirstOrDefault(k => k.Id == kioskId);

    /// <summary>Tells the cashier that a device was blocked, and writes it in the audit trail at most once an hour.</summary>
    public async Task ReportAttackAsync(string address, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var write = signal.LastAttack is not { } last || now - last.At >= TimeSpan.FromHours(1);
        signal.RaiseAttack(new SelfOrderAttack(address, now));
        if (write && await device.GetAsync(cancellationToken) is { } d)
        {
            await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(new AuditEntry("selforder.blocked", "device", d.DeviceId, d.TenantId, d.BranchId,
                d.DeviceId, null, null, AuditJson.Of(new { address })), ct), cancellationToken);
        }
    }

    // ---- Menu ----
    /// <summary>The menu board with every choice, as a customer sees it. Items without a price are left out.</summary>
    public async Task<CustomerMenu> MenuAsync(CancellationToken cancellationToken = default)
    {
        var actor = await EnsureOpenAsync(null, cancellationToken);
        var board = await fastFood.BoardForAsync(actor, cancellationToken);
        var choices = new Dictionary<Guid, IReadOnlyList<CustomerSection>>();
        foreach (var tile in board.Categories.SelectMany(c => c.Tiles).DistinctBy(t => t.ProductId).Where(HasChoices))
        {
            choices[tile.ProductId] = Sections(new ItemPicker(await fastFood.ChoicesForAsync(actor, tile.ProductId, true, cancellationToken)));
        }

        var categories = board.Categories
            .Select(c => new CustomerCategory(c.Id, c.Name, c.Tiles.Where(t => t.Price is not null)
                .Select(t => new CustomerItem(t.ProductId, t.Name, t.Price!.Value, t.ImageFile, t.SoldOut, choices.GetValueOrDefault(t.ProductId) ?? []))
                .ToList()))
            .Where(c => c.Items.Count > 0).ToList();
        return new CustomerMenu(await StoreNameAsync(actor.TenantId, cancellationToken), categories);
    }

    private static bool HasChoices(TillTile t) => t.Price is not null && (t.HasSizes || t.HasMeals || t.HasAddOns);

    private static List<CustomerSection> Sections(ItemPicker picker)
    {
        var sections = new List<CustomerSection>();
        if (picker.Size is { } size)
        {
            sections.Add(Section(size, _ => []));
        }

        if (picker.Meal is { } meal)
        {
            sections.Add(Section(meal, option =>
            {
                picker.Toggle(meal, option);
                return picker.Parts.Select(p => Section(p, _ => [])).ToList();
            }));
        }

        sections.AddRange(picker.Groups.Select(g => Section(g, _ => [])));
        return sections;
    }

    private static CustomerSection Section(PickSection s, Func<PickOption, IReadOnlyList<CustomerSection>> inside) =>
        new(KeyOf(s), s.Kind switch { PickKind.Size => "size", PickKind.Meal => "meal", PickKind.MealPart => "part", _ => "extras" }, s.Name, s.Min, s.Max,
            s.Options.Select(o => new CustomerOption(KeyOf(s, o), o.Name, o.Price, o.Amount, o.Unavailable, inside(o))).ToList());

    private static string KeyOf(PickSection s) => s.Kind switch
    {
        PickKind.Size => "size",
        PickKind.Meal => "meal",
        PickKind.MealPart => $"part:{s.Id:N}",
        _ => $"extras:{s.Id:N}",
    };

    private static string KeyOf(PickSection s, PickOption o) => s.Kind switch
    {
        PickKind.Size => $"{o.UnitId:N}",
        PickKind.Meal => o.MealId is null ? "none" : o.Large ? $"{o.MealId:N}:large" : $"{o.MealId:N}",
        _ => o.ProductId is null ? $"text:{o.Name}" : $"{o.ProductId:N}",
    };

    // ---- Order ----
    /// <summary>What the customer will pay before any discount at the counter, priced the way the till does.</summary>
    public async Task<decimal> PriceAsync(SelfOrderRequest request, SelfOrderSource source = SelfOrderSource.Kiosk, CancellationToken cancellationToken = default)
    {
        var actor = await EnsureOpenAsync(source, cancellationToken);
        return (await BuildAsync(actor, request, cancellationToken)).Priced.Total;
    }

    /// <summary>Puts a kiosk's order on the till's "Waiting to pay" list and gives the customer its number.</summary>
    public Task<SelfOrderReceived> SubmitAsync(PairedKiosk kiosk, SelfOrderRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kiosk);
        return SubmitAsync(new Sender(SelfOrderSource.Kiosk, kiosk.Name, $"kiosk:{kiosk.Id:N}", MaxWaitingPerKiosk, null), request, cancellationToken);
    }

    /// <summary>The same for a customer's phone. A phone has one unpaid order at a time.</summary>
    /// <param name="phone">What the till knows this phone by.</param>
    /// <param name="online">It came through the server, so its owner may be anywhere.</param>
    /// <param name="address">Where it came from. All phones may share one address, when the store has a second router.</param>
    public Task<SelfOrderReceived> SubmitFromPhoneAsync(string phone, string address, SelfOrderRequest request, bool online = false,
        CancellationToken cancellationToken = default) =>
        SubmitAsync(online ? new Sender(SelfOrderSource.Phone, "Phone, internet", $"internet:{address}", MaxWaitingFromInternet, "internet:" + phone)
            : new Sender(SelfOrderSource.Phone, "Phone", $"address:{address}", MaxWaitingFromPhones, phone), request, cancellationToken);

    private const string AllPhones = "phones";

    private sealed record Sender(SelfOrderSource Source, string Name, string From, int MaxWaiting, string? Phone);

    private async Task<SelfOrderReceived> SubmitAsync(Sender sender, SelfOrderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty)
        {
            throw new ValidationException("The order has no id.");
        }

        var actor = await EnsureOpenAsync(sender.Source, cancellationToken);
        var settings = await ReadSettingsAsync(appSettings, cancellationToken);

        // The answer got lost and the customer tapped again: same order, same number, also when the menu changed meanwhile.
        if (await orders.FindByRequestAsync(actor.DeviceId, request.RequestId, cancellationToken) is { } already)
        {
            return new SelfOrderReceived(already.Code, already.Total.Amount, settings.Minutes);
        }

        var now = clock.UtcNow;
        var since = settings.UnpaidSince(now);
        if (!pace.MaySend(sender.From, SelfOrderPace.MaxOrders) || (sender.Phone is not null && !pace.MaySend(AllPhones, SelfOrderPace.MaxPhoneOrders)))
        {
            throw Busy();
        }

        if (sender.Phone is not null && pace.LastOrderOf(sender.Phone) is { } lastId && await orders.GetAsync(lastId, cancellationToken) is { } last
            && last.Status == SelfOrderStatus.Waiting && last.PlacedAt > since)
        {
            throw new SelfOrderRefusedException(SelfOrderRefusal.Busy, $"Your order {last.Code} is not paid yet. Pay it at the counter first, or ask the cashier to change it.");
        }

        var (cart, priced) = await BuildAsync(actor, request, cancellationToken);
        if (priced.Total != request.Total)
        {
            throw Changed();
        }

        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        var today = StoreTime.Bounds(StoreTime.Day(now, zone), zone).From;
        SelfOrder? order = null;
        var added = false;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            added = false;
            order = await orders.FindByRequestAsync(actor.DeviceId, request.RequestId, ct); // two taps at the same moment
            if (order is not null)
            {
                return;
            }

            await CloseOldAsync(orders, actor.DeviceId, since, now, ct);
            var waiting = (await orders.ListWaitingAsync(actor.DeviceId, ct)).Where(o => o.PlacedAt > since).ToList();
            if (waiting.Count >= MaxWaiting || waiting.Count(o => o.Source == sender.Source && o.SourceName == sender.Name) >= sender.MaxWaiting)
            {
                throw Busy();
            }

            var number = await orders.LastNumberAsync(actor.DeviceId, today, ct) + 1;
            order = Rule(() => new SelfOrder(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, request.RequestId, number, sender.Source,
                sender.Name, cart.OrderType, cart.CustomerName, JsonSerializer.Serialize(cart, Json), request.Lines!.Sum(l => l.Quantity),
                new Money(priced.Total), now));
            orders.Add(order);
            added = true;
        }, cancellationToken);
        if (added)
        {
            pace.Sent(sender.Phone is null ? [sender.From] : [sender.From, AllPhones]);
        }

        if (sender.Phone is not null)
        {
            pace.Remember(sender.Phone, order!.Id);
        }

        signal.RaiseOrders();
        return new SelfOrderReceived(order!.Code, order.Total.Amount, settings.Minutes);
    }

    /// <summary>Expires what waited too long and deletes what was closed long ago. Call it inside a unit of work.</summary>
    internal static async Task CloseOldAsync(ISelfOrderRepository orders, Guid deviceId, DateTimeOffset unpaidSince, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var old in (await orders.ListWaitingAsync(deviceId, ct)).Where(o => o.PlacedAt <= unpaidSince))
        {
            old.Expire(now);
        }

        await orders.RemoveClosedBeforeAsync(deviceId, now - KeptFor, ct);
    }

    /// <summary>
    /// Turns the picks into a cart with the same rules as the till's choices panel, then prices it. Anything that no longer fits the
    /// menu is "changed", never an error the customer has to understand.
    /// </summary>
    private async Task<(CartInput Cart, PricedCart Priced)> BuildAsync(Actor actor, SelfOrderRequest request, CancellationToken ct)
    {
        var orderType = request.OrderType switch
        {
            nameof(OrderType.DineIn) => OrderType.DineIn,
            nameof(OrderType.TakeOut) => OrderType.TakeOut,
            _ => throw new ValidationException("Choose dine-in or take-out."),
        };
        if (request.Lines is not { Count: > 0 and <= MaxLines } wanted)
        {
            throw new ValidationException(request.Lines is { Count: > MaxLines } ? $"An order can have at most {MaxLines} items. {Counter}" : "The order is empty.");
        }

        if (wanted.Any(l => l is null || l.Quantity is < 1 or > MaxQuantity))
        {
            throw new ValidationException($"Order 1 to {MaxQuantity} of an item. For more, order at the counter.");
        }

        if (wanted.Sum(l => l.Quantity) > MaxItems)
        {
            throw new ValidationException($"An order here can have at most {MaxItems} items. For more, order at the counter.");
        }

        var name = string.IsNullOrWhiteSpace(request.Name) ? null : new string(request.Name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        name = name is { Length: > SelfOrder.NameMaxLength } ? name[..SelfOrder.NameMaxLength] : string.IsNullOrEmpty(name) ? null : name;

        // Only what is on the board can be ordered, also when the request names another product of the store.
        var onBoard = (await fastFood.BoardForAsync(actor, ct)).Categories.SelectMany(c => c.Tiles).Where(t => !t.SoldOut).Select(t => t.ProductId).ToHashSet();
        try
        {
            var views = new Dictionary<Guid, ItemChoicesView>();
            var lines = new List<CartLineInput>();
            foreach (var line in wanted)
            {
                if (!onBoard.Contains(line.ItemId))
                {
                    throw Changed();
                }

                if (!views.TryGetValue(line.ItemId, out var view))
                {
                    views[line.ItemId] = view = await fastFood.ChoicesForAsync(actor, line.ItemId, true, ct);
                }

                var picker = new ItemPicker(view);
                Choose(picker, line.Picks ?? []);
                picker.SetQuantity(line.Quantity);
                picker.Apply(lines);
            }

            var cart = new CartInput(PriceMode.Auto, lines, CustomerName: name, OrderType: orderType, FastFood: true);
            return (cart, (await pricer.PriceAsync(actor, cart, ct)).Cart);
        }
        catch (ValidationException ex)
        {
            throw Changed(ex); // the till's own words ("tick it available on Today's menu") are not for customers
        }
    }

    private static void Choose(ItemPicker picker, IReadOnlyList<SelfOrderPick> picks)
    {
        if (picks.Count > 60 || picks.Any(p => p?.Section is null || p.Option is null) || picks.Distinct().Count() != picks.Count)
        {
            throw Changed();
        }

        // The meal first: it brings the rows of its side and drink.
        foreach (var pick in picks.OrderBy(p => p.Section == "meal" ? 0 : 1))
        {
            var section = picker.Sections.FirstOrDefault(s => KeyOf(s) == pick.Section) ?? throw Changed();
            var option = section.Options.FirstOrDefault(o => KeyOf(section, o) == pick.Option) ?? throw Changed();
            picker.Toggle(section, option);
        }
    }

    private static SelfOrderRefusedException Busy() => new(SelfOrderRefusal.Busy, "Many orders are waiting now. " + Counter);

    private static SelfOrderRefusedException Changed(Exception? why = null) =>
        new(SelfOrderRefusal.Changed, "The menu just changed. Please check your order.", why);

    /// <summary>This till with nobody signed in, when it may take orders now.</summary>
    private async Task<Actor> EnsureOpenAsync(SelfOrderSource? source, CancellationToken ct)
    {
        if (!await IsOpenAsync(source, ct))
        {
            throw new SelfOrderRefusedException(SelfOrderRefusal.Closed, Counter);
        }

        var d = await device.GetRequiredAsync(ct);
        if (await access.IsReadOnlyAsync(d.TenantId, ct))
        {
            throw new SelfOrderRefusedException(SelfOrderRefusal.Closed, Counter);
        }

        try
        {
            await licences.EnsureCanSellAsync(ct);
        }
        catch (ValidationException ex)
        {
            throw new SelfOrderRefusedException(SelfOrderRefusal.Closed, Counter, ex); // the plan is the owner's matter, not the customer's
        }

        return new Actor(Guid.Empty, d.TenantId, d.BranchId, d.DeviceId, false);
    }

    private async Task<string> StoreNameAsync(Guid tenantId, CancellationToken ct) => (await tenants.GetAsync(tenantId, ct))?.Name ?? "Menu";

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
}
