using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Portal;

public sealed record PortalStockView(IReadOnlyList<PortalStore> Stores, PortalStore? Store, IReadOnlyList<PortalStockItem> Rows, int Total, int Page, int PageSize,
    PortalFilterChoices Filter, bool LowOnly);

/// <param name="Factor">How many base units one of it holds.</param>
public sealed record PortalUnitChoice(Guid UnitId, string Code, decimal Factor);

/// <param name="Serials">What identifies one unit of it.</param>
/// <param name="Here">Its units with a serial number that are in stock at this branch, newest first.</param>
public sealed record PortalStockItemView(PortalStore Store, PortalStockItem Item, SerialTracking Serials, IReadOnlyList<PortalUnitChoice> Units,
    IReadOnlyList<PortalStockEntry> History, IReadOnlyList<string> CountWarnings, IReadOnlyList<PortalSerialUnit> Here)
{
    /// <summary>The service whose stock this is.</summary>
    public BusinessArea Service { get; init; } = BusinessArea.Store;

    /// <summary>The business has several services, so the page says which one.</summary>
    public bool ShowService { get; init; }

    public bool HasSerials => Serials != SerialTracking.None;

    /// <summary>In stock without a serial number on the list; below zero when more are listed than there are. Serial numbers
    /// are kept per branch, so what its other services have counts too.</summary>
    public decimal Unlisted => HasSerials ? Item.OnHand + Item.Others.Sum(o => o.OnHand) - Here.Count : 0;
}

/// <summary>What can be picked on a delivery line: one product in one of its units.</summary>
/// <param name="Services">The services that list it.</param>
/// <param name="Codes">The barcodes that mean this unit; with one unit the SKU too.</param>
public sealed record PortalReceiveChoice(Guid ProductId, Guid UnitId, string Label, Guid? CategoryId, BusinessArea Services, IReadOnlyList<string> Codes)
{
    public decimal Factor { get; init; } = 1;

    public string UnitCode { get; init; } = string.Empty;

    public string BaseUnitCode { get; init; } = string.Empty;

    /// <summary>What identifies one unit of it; the page then asks for the serial numbers.</summary>
    public SerialTracking Serials { get; init; }
}

public sealed record PortalReceiveForm(IReadOnlyList<PortalStore> Stores, IReadOnlyList<PortalReceiveChoice> Choices, IReadOnlyList<string> Suppliers,
    IReadOnlyList<PortalNamed> Categories, IReadOnlyList<PortalAreaChoice> Services)
{
    /// <summary>In one service: the items it doesn't use, to say where a scanned one belongs.</summary>
    public IReadOnlyList<PortalReceiveChoice> Elsewhere { get; init; } = [];
}

/// <param name="Item">A label of the list, a barcode, an SKU or the exact name.</param>
/// <param name="UnitCost">Cost of one of the picked unit, e.g. of one sack.</param>
/// <param name="Quantity">Empty only with serial numbers: then it is as many as those.</param>
/// <param name="Remark">Only words: the whole quantity goes into the stock.</param>
/// <param name="Serials">As typed, one unit per row (<see cref="PortalSerials.Read"/>).</param>
/// <param name="ExpiresOn">The date on the pack; an item with two dates gets two lines.</param>
public sealed record PortalReceiveLine(string Item, decimal? Quantity, decimal UnitCost, string? Remark = null, string? Serials = null, DateOnly? ExpiresOn = null);

public enum PortalDeliveryPaid
{
    /// <summary>Nothing is written in the supplier's account.</summary>
    InFull = 1,
    NotYet = 2,
    Partly = 3,
}

/// <param name="PaidAmount">With <see cref="PortalDeliveryPaid.Partly"/>.</param>
/// <param name="DueDate">Empty: the supplier's days to pay, if any.</param>
/// <param name="Service">The service whose stock it goes into (docs/SPRINT-39.md); null = each item's own.</param>
public sealed record PortalDelivery(Guid Id, Guid StoreId, string? Supplier, string? Reference, string? Notes, IReadOnlyList<PortalReceiveLine> Lines,
    PortalDeliveryPaid Paid = PortalDeliveryPaid.InFull, decimal? PaidAmount = null, DateOnly? DueDate = null, BusinessArea? Service = null);

public enum PortalCorrectionKind
{
    Add = 1,
    TakeOut = 2,

    /// <summary>The shelf was counted: the stock moves by the difference with what the page showed.</summary>
    Counted = 3,
}

/// <param name="Quantity">Empty only with serial numbers: then it is as many as those.</param>
/// <param name="Shown">The stock the page showed when the owner counted.</param>
/// <param name="Serials">Which units are added or taken out, one per row.</param>
public sealed record PortalCorrection(Guid Id, Guid StoreId, Guid ProductId, PortalCorrectionKind Kind, Guid UnitId, decimal? Quantity, decimal Shown,
    AdjustmentReason? Reason, string? Notes, string? Serials = null, BusinessArea? Service = null);

public sealed record PortalOpening(Guid StoreId, decimal Quantity, decimal UnitCost);

/// <summary>Goods that go from one service of a branch to another, at once (docs/SPRINT-39.md).</summary>
/// <param name="Id">Made with the form: sending the same form twice moves them once.</param>
public sealed record PortalServiceMove(Guid Id, Guid StoreId, BusinessArea From, BusinessArea To, string? Notes, IReadOnlyList<PortalTransferLine> Lines);

/// <summary>
/// The owner receives deliveries and corrects stock on the portal, for the store they pick (docs/SPRINT-23.md). The rules are the
/// tills' own (InventoryHandler); the changes join the store's numbered stock log, so every till of the store gets them.
/// </summary>
public sealed class PortalStockHandler(IPortalStockStore stock, IPortalCatalogStore catalog, IPortalQueries queries, IPortalAuditLog audit, IClock clock,
    IAccountStore accounts, PortalItemFilters filters, PortalPayablesHandler payables, IPortalSerialStore serials)
{
    public const int PageSize = 50;
    public const int HistoryShown = 30;
    public const int DocumentsShown = 50;
    public const int MaxLines = 200;
    public const int MaxRemark = 120;

    /// <summary>Units of one item at one branch that a page lists.</summary>
    public const int MaxUnits = 5000;
    private const decimal MaxQuantity = 9_999_999m;
    private const decimal MaxCost = 99_999_999m;

    public async Task<PortalStockView> ListAsync(PortalActor actor, Guid? storeId, PortalItemFilter filter, bool lowOnly, int page, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        var store = stores.FirstOrDefault(s => s.Id == storeId) ?? stores.FirstOrDefault();
        page = Math.Max(1, page);
        var (choices, query) = await filters.ResolveAsync(actor, filter, ct);
        if (store is null)
        {
            return new PortalStockView(stores, null, [], 0, page, PageSize, choices, lowOnly);
        }

        query = query with { NotSoldHere = (await filters.PlacesAsync(actor, ct)).NotSoldAt(store.Id) };
        var (rows, total) = await stock.ItemsAsync(actor.TenantId, store.Id, query, lowOnly, (page - 1) * PageSize, PageSize, ct);
        return new PortalStockView(stores, store, rows, total, page, PageSize, choices, lowOnly);
    }

    public async Task<PortalStockItemView> ItemAsync(PortalActor actor, Guid storeId, Guid productId, BusinessArea? service, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var store = await StoreAsync(actor, storeId, ct);
        var places = await filters.PlacesAsync(actor, ct);
        var place = places.Of(productId, service);
        var item = await stock.ItemAsync(actor.TenantId, storeId, productId, place, ct) ?? throw new PortalNotFoundException("This stock item is not in your business.");
        var product = await ProductAsync(actor, productId, ct);
        var codes = await catalog.UnitsAsync(actor.TenantId, ct);
        return new PortalStockItemView(store, item, Tracking(product), Units(product).Select(u => new PortalUnitChoice(u.UnitId, Label(product, u.UnitId, codes), u.Factor)).ToList(),
            await stock.HistoryAsync(actor.TenantId, storeId, productId, place, HistoryShown, ct), await CountWarningsAsync(actor, storeId, ct),
            Tracking(product) == SerialTracking.None ? [] : await InStockAsync(actor, store, productId, ct))
        {
            Service = place, ShowService = !ServiceRules.IsOne(places.Active),
        };
    }

    /// <summary>Units with a serial number that are in stock at a branch, also the ones set aside for a customer; newest first.</summary>
    internal async Task<IReadOnlyList<PortalSerialUnit>> InStockAsync(PortalActor actor, PortalStore store, Guid? productId, CancellationToken ct) =>
        PortalSerials.Units(await serials.HereAsync(actor.TenantId, store.Id, productId, null, MaxUnits, ct),
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.UtcNow, PortalPeriod.Zone(store.TimeZone)).DateTime))
            .Where(u => u.InStock).OrderByDescending(u => u.Since).ThenBy(u => u.Serial, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Units that leave are named: only as many may go without a serial number as the branch has unlisted ones. A counter lets a cashier skip the scan;
    /// here the list is on the page.
    /// </summary>
    private async Task EnsureNamedAsync(PortalActor actor, PortalStore store, Guid productId, string name, decimal quantity, int named, CancellationToken ct)
    {
        var listed = (await InStockAsync(actor, store, productId, ct)).Count;
        var onHand = (await stock.ItemAsync(actor.TenantId, store.Id, productId, null, ct))?.OnHand ?? 0;
        var unlisted = Math.Max(0, onHand - listed);
        if (quantity <= onHand && quantity - named > unlisted) // more than there is gets its own message
        {
            throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture,
                $"{name}: choose the serial number of each unit ({named} of {quantity:0.####} chosen{(unlisted > 0 ? $"; {unlisted:0.####} in stock have none" : string.Empty)})."));
        }
    }

    /// <summary>A till that has not been in touch may hold sales the server doesn't know, and a count would take them off twice.</summary>
    internal async Task<IReadOnlyList<string>> CountWarningsAsync(PortalActor actor, Guid storeId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return (await queries.DevicesAsync(actor.TenantId, ct)).Where(d => d.StoreId == storeId && !d.IsBlocked)
            .Where(d => d.Waiting > 0 || d.LastSyncAt is not { } seen || now - seen > StockFreshnessHandler.TillSilent)
            .Select(d => d.Name).ToList();
    }

    /// <param name="service">Only what this service uses.</param>
    public async Task<PortalReceiveForm> ReceiveFormAsync(PortalActor actor, BusinessArea? service = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var products = await StockProductsAsync(actor, ct);
        var suppliers = (await catalog.MasterAsync(actor.TenantId, "supplier", ct)).Select(s =>
        {
            using var doc = JsonDocument.Parse(s.PayloadJson);
            var active = !doc.RootElement.TryGetProperty("status", out var st) || st.GetString() != "Inactive";
            return active && doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
        }).OfType<string>().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var active = await filters.ActiveAsync(actor, ct);
        var all = Choices(products, await catalog.UnitsAsync(actor.TenantId, ct), active);
        var choices = service is { } show && active.HasFlag(show) ? all.Where(c => (c.Services & show) != 0).ToList() : all;
        var used = choices.Select(c => c.CategoryId).ToHashSet();
        return new PortalReceiveForm(await queries.StoresAsync(actor.TenantId, ct), choices, suppliers,
            (await catalog.CategoriesAsync(actor.TenantId, ct)).Where(c => used.Contains(c.Id)).ToList(), PortalItemFilters.Services(active))
        {
            Elsewhere = all.Except(choices).ToList(),
        };
    }

    /// <returns>The document's number.</returns>
    public async Task<string> ReceiveAsync(PortalActor actor, PortalDelivery input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, input.StoreId, ct);
        if (input.Lines.Count == 0)
        {
            throw new PortalCatalogException("Add at least one item.");
        }

        if (input.Lines.Count > MaxLines)
        {
            throw new PortalCatalogException($"A delivery can have at most {MaxLines} lines. Split it in two.");
        }

        var products = await StockProductsAsync(actor, ct);
        var units = await UnitInfoAsync(actor, ct);
        var places = await filters.PlacesAsync(actor, ct);
        var choices = Choices(products, units.ToDictionary(u => u.Key, u => u.Value.Words), BusinessArea.All);
        var lines = new List<PortalStockLinePost>();
        var named = new List<PortalSerialChange>();
        var counted = new List<PortalReceiveLine>();
        var supplier = Clean(input.Supplier, 100, "supplier");
        var today = ExpiryEstimate.Today(clock.UtcNow, PortalPeriod.Zone(store.TimeZone));
        foreach (var line in input.Lines)
        {
            var (product, unit) = Find(line.Item, products, choices);
            EnsureSoldAt(product.Product, store);
            EnsureUsedIn(places, product.Id, product.Product.Name, input.Service);
            CheckCost(line.UnitCost, product.Product.Name);
            if (line.ExpiresOn is { } expires && (expires <= today || !StockExpiry.IsPossible(expires)))
            {
                throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture,
                    $"{product.Product.Name}: the expiration date {expires:MMM d, yyyy} is not in the future. Check the pack."));
            }

            var factor = Units(product.Product).First(u => u.UnitId == unit).Factor;
            var (quantity, received) = Counted(product.Product, line.Quantity, factor, line.Serials);
            var delta = InBase(product.Product.Name, quantity, unit, factor, units);
            PortalSerials.CheckCount(product.Product.Name, received.Count, delta);
            counted.Add(line with { Quantity = quantity });
            named.AddRange(received.Select(u => new PortalSerialChange(product.Id, product.Product.Sku, product.Product.Name, u, SerialEntryType.Received,
                PortalSerialNeeds.NotInStock, supplier)));
            lines.Add(new PortalStockLinePost(Guid.CreateVersion7(), product.Id, product.Product.Name, places.Receives(product.Id, input.Service), nameof(StockMovementType.Receipt), delta, unit, quantity,
                new Money(line.UnitCost / factor).Amount, Remark: Clean(line.Remark, MaxRemark, "remark")) { ExpiresOn = line.ExpiresOn });
        }

        PortalSerials.CheckTotal(named.Count);
        var owed = await payables.OwedAsync(actor, store, input with { Lines = counted }, ct);
        await UseInAsync(actor, places, lines.Select(l => (l.ProductId, l.Service)), ct);
        return await PostAsync(actor, store, new PortalStockPost(input.Id, actor.TenantId, store.Id, actor.UserId, nameof(StockDocumentType.Delivery),
            supplier, Clean(input.Reference, 60, "reference"), null, Clean(input.Notes, 300, "note"), lines,
            Owed: owed, Units: named, Service: places.Checked(input.Service)), "stock.received", ct);
    }

    /// <summary>Each service receives its own items; another one is first added to it by the owner.</summary>
    private static void EnsureUsedIn(PortalPlaces places, Guid productId, string name, BusinessArea? service)
    {
        var areas = places.AreasOf(productId);
        if (places.Checked(service) is { } here && !new AreaFilter(here, places.Active).Includes(areas))
        {
            throw new PortalCatalogException($"{name} is in {string.Join(" and ", BusinessAreas.Each(areas & places.Active).Select(BusinessAreas.Title))}, not in {BusinessAreas.Title(here)}. "
                + $"Receive it there. If {BusinessAreas.Title(here)} uses it too, open the product and tick {BusinessAreas.Title(here)} under Used in.");
        }
    }

    /// <summary>
    /// A service that gets goods of an item it did not use yet uses it from now on, as on a counter. Saved first: should the stock then not be saved, the
    /// item is only listed there with nothing in stock.
    /// </summary>
    internal async Task UseInAsync(PortalActor actor, PortalPlaces places, IEnumerable<(Guid ProductId, BusinessArea Service)> arriving, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var writes = new List<PortalMasterWrite>();
        foreach (var item in arriving.Distinct().Where(a => (places.AreasOf(a.ProductId) & a.Service) == 0).GroupBy(a => a.ProductId, a => a.Service))
        {
            if (await catalog.ProductAsync(actor.TenantId, item.Key, ct) is not { } found)
            {
                continue; // deleted meanwhile: only its stock changes
            }

            writes.Add(PortalCatalogHandler.WithAreas(item.Key, found, item.Aggregate(places.AreasOf(item.Key), (all, s) => all | s), now));
        }

        if (writes.Count > 0 && !await catalog.SaveAsync(actor.TenantId, actor.UserId, writes, now, ct))
        {
            throw new PortalCatalogException("One of the items was changed at the same moment on a counter. Try again.");
        }
    }

    /// <summary>Moves goods to another service of the same branch: nothing is on the way, so both stocks change together.</summary>
    public async Task<string> MoveAsync(PortalActor actor, PortalServiceMove input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, input.StoreId, ct);
        var places = await filters.PlacesAsync(actor, ct);
        if (places.Checked(input.From) != input.From || places.Checked(input.To) != input.To || input.From == input.To)
        {
            throw new PortalCatalogException("Choose another service to send to.");
        }

        if (input.Lines.Count is 0 or > MaxLines)
        {
            throw new PortalCatalogException(input.Lines.Count == 0 ? "Add at least one item." : $"A transfer can have at most {MaxLines} lines. Split it in two.");
        }

        var products = await StockProductsAsync(actor, ct);
        var units = await UnitInfoAsync(actor, ct);
        var choices = Choices(products, units.ToDictionary(u => u.Key, u => u.Value.Words), BusinessArea.All);
        var lines = new List<PortalStockLinePost>();
        foreach (var line in input.Lines)
        {
            var (product, unit) = Find(line.Item, products, choices);
            var p = product.Product;
            if (places.Of(product.Id, input.From) != input.From)
            {
                throw new PortalCatalogException($"{p.Name} is not used in {BusinessAreas.Title(input.From)}, so there is none to send.");
            }

            var quantity = line.Quantity ?? throw new PortalCatalogException($"Type the quantity of {p.Name}.");
            var moved = InBase(p.Name, quantity, unit, Units(p).First(u => u.UnitId == unit).Factor, units);
            lines.Add(new PortalStockLinePost(Guid.CreateVersion7(), product.Id, p.Name, input.From, nameof(StockMovementType.TransferOut), -moved, unit, quantity, null));
            lines.Add(new PortalStockLinePost(Guid.CreateVersion7(), product.Id, p.Name, input.To, nameof(StockMovementType.TransferIn), moved, unit, quantity, null));
        }

        await UseInAsync(actor, places, lines.Where(l => l.Delta > 0).Select(l => (l.ProductId, l.Service)), ct);
        return await PostAsync(actor, store, new PortalStockPost(input.Id, actor.TenantId, store.Id, actor.UserId, nameof(StockDocumentType.ServiceTransfer), null, null, null,
            Clean(input.Notes, 300, "note"), lines, Service: input.From, ToService: input.To), "stock.service_transfer", ct);
    }

    public async Task<string> CorrectAsync(PortalActor actor, PortalCorrection input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, input.StoreId, ct);
        var product = await ProductAsync(actor, input.ProductId, ct);
        if (product.Type != ProductType.Stock)
        {
            throw new PortalCatalogException($"{product.Name} is not a stock item, so it has no stock.");
        }

        var counted = input.Kind == PortalCorrectionKind.Counted;
        // A count changes only how many there are; which units they are is put right on the list of serial numbers, as on a counter.
        var tracking = counted ? SerialTracking.None : Tracking(product);
        var named = tracking == SerialTracking.None ? [] : PortalSerials.Read(input.Serials, tracking, product.Name);
        PortalSerials.CheckTotal(named.Count);
        if (input.Quantity is null)
        {
            input = named.Count > 0 ? input with { Quantity = named.Count, UnitId = product.BaseUnitId } : throw new PortalCatalogException("Type the quantity.");
        }

        var factor = Units(product).Where(u => u.UnitId == input.UnitId).Select(u => (decimal?)u.Factor).FirstOrDefault()
                     ?? throw new PortalCatalogException("Choose one of the item's units.");
        var units = await UnitInfoAsync(actor, ct);
        var amount = InBase(product.Name, input.Quantity!.Value, input.UnitId, factor, units, zeroAllowed: counted);
        var delta = input.Kind switch
        {
            PortalCorrectionKind.Add => amount,
            PortalCorrectionKind.TakeOut => -amount,
            PortalCorrectionKind.Counted => amount - input.Shown,
            _ => throw new PortalCatalogException("Choose what to do: add, take out or counted."),
        };
        if (delta == 0)
        {
            throw new PortalCatalogException("The count is the same as the stock, so there is nothing to change.");
        }

        if (!counted && (input.Reason is not { } reason || !Enum.IsDefined(reason)))
        {
            throw new PortalCatalogException("Choose a reason.");
        }

        PortalSerials.CheckCount(product.Name, named.Count, amount);
        if (input.Kind == PortalCorrectionKind.TakeOut && tracking != SerialTracking.None)
        {
            await EnsureNamedAsync(actor, store, input.ProductId, product.Name, amount, named.Count, ct);
        }

        var places = await filters.PlacesAsync(actor, ct);
        var place = places.Of(input.ProductId, input.Service);
        var type = counted ? StockMovementType.CountVariance : delta > 0 ? StockMovementType.AdjustmentIn : StockMovementType.AdjustmentOut;
        var why = counted ? null : input.Reason.ToString();
        var line = new PortalStockLinePost(Guid.CreateVersion7(), input.ProductId, product.Name, place, type.ToString(), delta, counted ? product.BaseUnitId : input.UnitId,
            counted ? Math.Abs(delta) : input.Quantity.Value, null, why);
        return await PostAsync(actor, store, new PortalStockPost(input.Id, actor.TenantId, store.Id, actor.UserId,
            counted ? nameof(StockDocumentType.Count) : nameof(StockDocumentType.Adjustment), null, null, why, Clean(input.Notes, 300, "note"), [line],
            Units: named.Select(u => delta > 0
                ? new PortalSerialChange(input.ProductId, product.Sku, product.Name, u, SerialEntryType.Registered, PortalSerialNeeds.NotInStock, Note: InventoryHandler.ReasonText(input.Reason!.Value))
                : new PortalSerialChange(input.ProductId, product.Sku, product.Name, u, SerialEntryType.Removed, PortalSerialNeeds.InStockHere, Note: InventoryHandler.ReasonText(input.Reason!.Value)))
                .ToList(), Service: place), "stock.corrected", ct);
    }

    /// <summary>Takes the goods of one expiration date out of stock.</summary>
    internal async Task<string> TakeExpiredAsync(PortalActor actor, PortalStore store, Guid formId, PortalExpiry row, decimal found, CancellationToken ct)
    {
        var product = await ProductAsync(actor, row.ProductId, ct);
        var amount = InBase(product.Name, found, product.BaseUnitId, 1, await UnitInfoAsync(actor, ct));
        var why = nameof(AdjustmentReason.Expired);
        var line = new PortalStockLinePost(Guid.CreateVersion7(), row.ProductId, product.Name, row.Service, nameof(StockMovementType.AdjustmentOut), -amount, product.BaseUnitId, amount, null, why);
        return await PostAsync(actor, store, new PortalStockPost(formId, actor.TenantId, store.Id, actor.UserId, nameof(StockDocumentType.Adjustment), null, null, why,
            string.Create(CultureInfo.InvariantCulture, $"Expiration date {row.ExpiresOn:MMM d, yyyy}"), [line], Service: row.Service) { ClosesExpiry = row.Id }, "stock.expired_out", ct);
    }

    /// <summary>The first stock of a product just added on the portal, per store.</summary>
    internal async Task OpenAsync(PortalActor actor, Guid productId, BusinessArea? service, IReadOnlyList<PortalOpening> openings, CancellationToken ct)
    {
        if (openings.Count == 0)
        {
            return;
        }

        var place = (await filters.PlacesAsync(actor, ct)).Of(productId, service);
        var product = await ProductAsync(actor, productId, ct);
        foreach (var o in openings)
        {
            var store = await StoreAsync(actor, o.StoreId, ct);
            // The same form sent twice gives the same document id, so it counts once.
            var id = SeedIds.For(actor.TenantId, $"portal-opening:{productId:N}:{o.StoreId:N}");
            await PostAsync(actor, store, new PortalStockPost(id, actor.TenantId, store.Id, actor.UserId, nameof(StockDocumentType.Opening), null, null, null, null,
                [new PortalStockLinePost(Guid.CreateVersion7(), productId, product.Name, place, nameof(StockMovementType.Opening), o.Quantity, product.BaseUnitId, o.Quantity,
                    new Money(o.UnitCost).Amount)], OnlyWithoutHistory: true, Service: place), "stock.opened", ct);
        }
    }

    internal static void CheckOpening(string name, PortalOpening o, int decimals)
    {
        CheckCost(o.UnitCost, name);
        if (o.Quantity is <= 0 or > MaxQuantity || decimal.Round(o.Quantity, decimals) != o.Quantity)
        {
            throw new PortalCatalogException(decimals == 0
                ? "Opening stock must be a whole number above zero, or empty."
                : $"Opening stock must be above zero with at most {decimals} decimals, or empty.");
        }
    }

    public async Task SetLevelAsync(PortalActor actor, Guid storeId, Guid productId, BusinessArea? service, decimal level, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, storeId, ct);
        var place = (await filters.PlacesAsync(actor, ct)).Of(productId, service);
        var item = await stock.ItemAsync(actor.TenantId, storeId, productId, place, ct) ?? throw new PortalNotFoundException("This stock item is not in your business.");
        if (level is < 0 or > MaxQuantity || decimal.Round(level, 4) != level)
        {
            throw new PortalCatalogException("Type a low-stock level of zero or more.");
        }

        if (level == item.ReorderLevel)
        {
            return;
        }

        await stock.SetLevelAsync(actor.TenantId, storeId, productId, place, level, clock.UtcNow, ct);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "stock.level_set", $"{store.Code}: {item.Sku} {item.Name}: {Num(item.ReorderLevel)} to {Num(level)}", ct);
    }

    public Task<IReadOnlyList<PortalStockDocument>> DocumentsAsync(PortalActor actor, Guid? storeId, BusinessArea? service, CancellationToken ct = default) =>
        stock.DocumentsAsync(actor.TenantId, storeId, service, DocumentsShown, ct);

    public async Task<(PortalStockDocument Document, PortalStore Store, IReadOnlyList<PortalStockDocumentLine> Lines)> DocumentAsync(PortalActor actor, Guid id,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (doc, lines) = await stock.DocumentAsync(actor.TenantId, id, ct) ?? throw new PortalNotFoundException("This record is not in your business.");
        var store = await StoreAsync(actor, doc.StoreId, ct);
        var units = (await serials.OfDocumentAsync(actor.TenantId, doc.StoreId, id, ct)).ToLookup(e => e.Entry.ProductId, e => Unit(e.Entry).Display);
        var first = new HashSet<Guid>(); // an item on two lines shows its units once
        return (doc, store, lines.Select(l => units.Contains(l.ProductId) && first.Add(l.ProductId) ? l with { Serials = units[l.ProductId].ToList() } : l).ToList());
    }

    private static UnitSerial Unit(SerialEntryPayload e) => new(e.Serial, e.Serial2);

    /// <summary>Takes a portal document back with opposite stock changes; the original stays (nothing is ever deleted).</summary>
    public async Task<string> CancelAsync(PortalActor actor, Guid id, CancellationToken ct = default)
    {
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var (doc, store, lines) = await DocumentAsync(actor, id, ct);
        if (doc.ReversalOfId is not null)
        {
            throw new PortalCatalogException("A cancellation can't be cancelled. Enter it again instead.");
        }

        if (doc.ToService is { } went)
        {
            throw new PortalCatalogException($"Goods can't be un-sent. Make a transfer from {BusinessAreas.Title(went)} back to {BusinessAreas.Title(doc.Service!.Value)}.");
        }

        if (doc.ReversedBy is not null)
        {
            throw new PortalCatalogException($"{doc.Number} was already cancelled by {doc.ReversedBy}.");
        }

        // What it brought in leaves again (refused when a unit was sold meanwhile), what it took out comes back.
        var note = $"Cancels {doc.Number}";
        var units = (await serials.OfDocumentAsync(actor.TenantId, store.Id, id, ct)).Select(e => e.Entry).Select(e => e.Type == SerialEntryType.Removed
            ? new PortalSerialChange(e.ProductId, e.Sku, e.ProductName, Unit(e), SerialEntryType.BackInStock, PortalSerialNeeds.Away, Note: note)
            : new PortalSerialChange(e.ProductId, e.Sku, e.ProductName, Unit(e), SerialEntryType.Removed, PortalSerialNeeds.InStockHere, Note: note)).ToList();
        return await PostAsync(actor, store, new PortalStockPost(Guid.CreateVersion7(), actor.TenantId, store.Id, actor.UserId, doc.Type, doc.Supplier, doc.Reference,
            doc.Reason, note, lines.Select(l => new PortalStockLinePost(Guid.CreateVersion7(), l.ProductId, l.Name, l.Service, l.Type, -l.Delta,
                l.UnitId ?? Guid.Empty, l.QuantityEntered ?? Math.Abs(l.Delta), l.UnitCost, doc.Reason, l.MovementId)).ToList(), doc.Id,
            Owed: await payables.TakenBackAsync(actor, doc, ct), Units: units, Service: doc.Service), "stock.cancelled", ct);
    }

    private async Task<string> PostAsync(PortalActor actor, PortalStore store, PortalStockPost post, string action, CancellationToken ct)
    {
        if (post.Id == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and retry.");
        }

        var posted = await stock.PostAsync(post with { Zone = PortalPeriod.Zone(store.TimeZone) }, clock.UtcNow, ct);
        if (posted.Problem is { } problem)
        {
            throw new PortalCatalogException(problem);
        }

        if (!posted.AlreadyPosted)
        {
            await audit.WriteAsync(actor.TenantId, actor.UserId, action, Cut($"{store.Code} {posted.Number}: " + string.Join("; ",
                (post.ToService is null ? post.Lines : post.Lines.Where(l => l.Delta > 0)).Select(l => $"{l.ProductName} {(l.Delta > 0 ? "+" : string.Empty)}{Num(l.Delta)}")
                    .Prepend(post.ToService is { } to ? $"{BusinessAreas.Title(post.Service!.Value)} to {BusinessAreas.Title(to)}" : null).OfType<string>()
                    .Prepend(post.Owed is { Count: > 0 } owed ? $"owed to the supplier {Num(owed.Sum(o => o.Amount))}" : null).OfType<string>()), 900), ct);
        }

        return posted.Number!;
    }

    /// <summary>What was typed or scanned on the lines of a transfer, as items in their units.</summary>
    internal async Task<IReadOnlyList<StockTransferLine>> TransferLinesAsync(PortalActor actor, PortalStore from, PortalStore to, IReadOnlyList<PortalTransferLine> lines, CancellationToken ct)
    {
        var products = await StockProductsAsync(actor, ct);
        var units = await UnitInfoAsync(actor, ct);
        var choices = Choices(products, units.ToDictionary(u => u.Key, u => u.Value.Words), BusinessArea.All);
        var result = lines.Select(line =>
        {
            var (product, unit) = Find(line.Item, products, choices);
            var p = product.Product;
            EnsureSoldAt(p, to);
            var factor = Units(p).First(u => u.UnitId == unit).Factor;
            var (typed, named) = Counted(p, line.Quantity, factor, line.Serials);
            var quantity = InBase(p.Name, typed, unit, factor, units);
            PortalSerials.CheckCount(p.Name, named.Count, quantity);
            return new StockTransferLine(product.Id, p.Sku, p.Name, unit, choices.First(c => c.ProductId == product.Id && c.UnitId == unit).UnitCode, new Quantity(factor),
                units.GetValueOrDefault(p.BaseUnitId)?.Code ?? "?", new Quantity(quantity), Money.Zero, named.Select(u => u.Text).ToList());
        }).ToList();
        PortalSerials.CheckTotal(result.Sum(l => l.Serials.Count));
        var tracked = products.Where(p => Tracking(p.Product) != SerialTracking.None).Select(p => p.Id).ToHashSet();
        foreach (var item in result.Where(l => tracked.Contains(l.ProductId)).GroupBy(l => l.ProductId))
        {
            await EnsureNamedAsync(actor, from, item.Key, item.First().ProductName, item.Sum(l => l.QuantityInBase.Value), item.Sum(l => l.Serials.Count), ct);
        }

        return result;
    }

    /// <summary>The quantity as typed, or as many as there are serial numbers; and those, checked for this item.</summary>
    private static (decimal Quantity, IReadOnlyList<UnitSerial> Units) Counted(RemoteProduct p, decimal? typed, decimal factor, string? serials)
    {
        var units = Tracking(p) == SerialTracking.None ? [] : PortalSerials.Read(serials, Tracking(p), p.Name);
        return (typed ?? (units.Count > 0 ? units.Count / factor : throw new PortalCatalogException($"Type the quantity of {p.Name}.")), units);
    }

    private async Task<PortalStore> StoreAsync(PortalActor actor, Guid storeId, CancellationToken ct) =>
        (await queries.StoresAsync(actor.TenantId, ct)).FirstOrDefault(s => s.Id == storeId) ?? throw new PortalNotFoundException("That branch is not in your business.");

    internal async Task<RemoteProduct> ProductAsync(PortalActor actor, Guid id, CancellationToken ct)
    {
        var found = await catalog.ProductAsync(actor.TenantId, id, ct) ?? throw new PortalNotFoundException("This product is not in your business.");
        using var doc = JsonDocument.Parse(found.PayloadJson);
        return ProductPayload.Read(doc.RootElement) ?? throw new PortalCatalogException("This product's record is incomplete. Save it once on a counter.");
    }

    /// <summary>Goods don't go to a branch that would not show them.</summary>
    internal static void EnsureSoldAt(RemoteProduct p, PortalStore store)
    {
        if (p.SoldAt is { Count: > 0 } branches && !branches.Contains(store.Id))
        {
            throw new PortalCatalogException($"{p.Name} is not sold at {store.Name}. Tick {store.Name} in the product first (Branches that sell it).");
        }
    }

    private sealed record StockProduct(Guid Id, RemoteProduct Product, BusinessArea Areas);

    private async Task<List<StockProduct>> StockProductsAsync(PortalActor actor, CancellationToken ct)
    {
        var result = new List<StockProduct>();
        foreach (var r in await catalog.MasterAsync(actor.TenantId, "product", ct))
        {
            using var doc = JsonDocument.Parse(r.PayloadJson);
            if (ProductPayload.Read(doc.RootElement) is { Type: ProductType.Stock, IsActive: true } p)
            {
                string? Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                result.Add(new StockProduct(r.Id, p, PortalBusinesses.AreasOf(new PortalProductArea(r.Id, Text("areas"), Text("type"), Text("serialTracking")))));
            }
        }

        return result.OrderBy(p => p.Product.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static List<PortalReceiveChoice> Choices(IReadOnlyList<StockProduct> products, IReadOnlyDictionary<Guid, UnitWords> units, BusinessArea active) =>
        products.SelectMany(p => Units(p.Product).Select(u =>
        {
            var unit = Label(p.Product, u.UnitId, units);
            var counted = Label(p.Product, p.Product.BaseUnitId, units);
            var holds = u.UnitId == p.Product.BaseUnitId ? unit : PackSizes.WithSize(unit, u.Factor, counted);
            return new PortalReceiveChoice(p.Id, u.UnitId, $"{p.Product.Name} · {holds} · {p.Product.Sku}", p.Product.CategoryId,
                (p.Areas & active) == 0 ? active : p.Areas & active,
                [.. p.Product.Barcodes.Where(b => b.UnitId == u.UnitId).Select(b => b.Code), .. Units(p.Product).Count() == 1 ? [p.Product.Sku] : Array.Empty<string>()])
            {
                Serials = Tracking(p.Product), Factor = u.Factor, UnitCode = unit, BaseUnitCode = counted,
            };
        })).ToList();

    private static (StockProduct Product, Guid Unit) Find(string typed, IReadOnlyList<StockProduct> products, IReadOnlyList<PortalReceiveChoice> choices)
    {
        var text = typed.Trim();
        if (choices.FirstOrDefault(c => string.Equals(c.Label, text, StringComparison.OrdinalIgnoreCase)) is { } choice)
        {
            return (products.First(p => p.Id == choice.ProductId), choice.UnitId);
        }

        foreach (var p in products)
        {
            if (p.Product.Barcodes.FirstOrDefault(b => string.Equals(b.Code, text, StringComparison.OrdinalIgnoreCase)) is { Code: not null } code)
            {
                return (p, code.UnitId);
            }
        }

        var hits = products.Where(p => string.Equals(p.Product.Sku, text, StringComparison.OrdinalIgnoreCase)
                                       || string.Equals(p.Product.Name, text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count != 1)
        {
            throw new PortalCatalogException(hits.Count == 0 ? $"\"{text}\" is not one of your stock items. Pick it from the list, or add it with New product." : $"More than one item is called \"{text}\". Pick it from the list.");
        }

        // A name alone doesn't say sack or kilo, and a wrong guess would be fifty times off.
        return Units(hits[0].Product).Count() == 1
            ? (hits[0], hits[0].Product.BaseUnitId)
            : throw new PortalCatalogException($"{hits[0].Product.Name} comes in more than one unit. Pick the right one from the list.");
    }

    /// <summary>The base unit first.</summary>
    private static IEnumerable<(Guid UnitId, decimal Factor)> Units(RemoteProduct p) =>
        new[] { (p.BaseUnitId, 1m) }.Concat(p.Units.Where(u => u.UnitId != p.BaseUnitId).Select(u => (u.UnitId, u.QuantityInBase.Value)));

    private static string Label(RemoteProduct p, Guid unit, IReadOnlyDictionary<Guid, UnitWords> units) =>
        PackSizes.Label(unit, p.BaseUnitId, Units(p), units.GetValueOrDefault);

    private static SerialTracking Tracking(RemoteProduct p) => p.Gadget?.Serials ?? SerialTracking.None;

    private async Task<Dictionary<Guid, PortalUnit>> UnitInfoAsync(PortalActor actor, CancellationToken ct) =>
        (await PortalUnit.ListAsync(catalog, actor.TenantId, ct)).ToDictionary(u => u.Id);

    private static decimal InBase(string name, decimal quantity, Guid unitId, decimal factor, Dictionary<Guid, PortalUnit> units, bool zeroAllowed = false)
    {
        if (quantity < 0 || (quantity == 0 && !zeroAllowed) || quantity > MaxQuantity)
        {
            throw new PortalCatalogException($"{name}: the quantity must be more than zero.");
        }

        if (units.TryGetValue(unitId, out var unit) && decimal.Round(quantity, unit.DecimalPlaces) != quantity)
        {
            throw new PortalCatalogException(unit.DecimalPlaces == 0 ? $"{name}: {unit.Label} is counted in whole numbers." : $"{name}: {unit.Label} allows at most {unit.DecimalPlaces} decimals.");
        }

        return new Quantity(quantity * factor).Value;
    }

    private static void CheckCost(decimal cost, string name)
    {
        if (cost is < 0 or > MaxCost)
        {
            throw new PortalCatalogException($"{name}: the cost must be between 0 and 99,999,999.");
        }
    }

    private static string? Clean(string? text, int max, string what)
    {
        var t = text?.Trim();
        return string.IsNullOrEmpty(t) ? null : t.Length <= max ? t : throw new PortalCatalogException($"The {what} can have at most {max} characters.");
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    private static string Num(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
