using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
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

public sealed record PortalStockItemView(PortalStore Store, PortalStockItem Item, bool HasSerials, IReadOnlyList<PortalUnitChoice> Units,
    IReadOnlyList<PortalStockEntry> History, IReadOnlyList<string> CountWarnings);

/// <summary>What can be picked on a delivery line: one product in one of its units.</summary>
/// <param name="Services">The services that list it.</param>
/// <param name="Codes">The barcodes that mean this unit; with one unit the SKU too.</param>
public sealed record PortalReceiveChoice(Guid ProductId, Guid UnitId, string Label, Guid? CategoryId, BusinessArea Services, IReadOnlyList<string> Codes)
{
    public decimal Factor { get; init; } = 1;

    public string UnitCode { get; init; } = string.Empty;

    public string BaseUnitCode { get; init; } = string.Empty;
}

/// <summary>Has serial numbers, so it is received on a counter; the scan box says so.</summary>
public sealed record PortalCounterItem(string Name, IReadOnlyList<string> Codes);

public sealed record PortalReceiveForm(IReadOnlyList<PortalStore> Stores, IReadOnlyList<PortalReceiveChoice> Choices, IReadOnlyList<string> Suppliers,
    IReadOnlyList<PortalNamed> Categories, IReadOnlyList<PortalAreaChoice> Services, IReadOnlyList<PortalCounterItem> CounterOnly);

/// <param name="Item">A label of the list, a barcode, an SKU or the exact name.</param>
/// <param name="UnitCost">Cost of one of the picked unit, e.g. of one sack.</param>
/// <param name="Remark">Only words: the whole quantity goes into the stock.</param>
public sealed record PortalReceiveLine(string Item, decimal Quantity, decimal UnitCost, string? Remark = null);

public enum PortalDeliveryPaid
{
    /// <summary>Nothing is written in the supplier's account.</summary>
    InFull = 1,
    NotYet = 2,
    Partly = 3,
}

/// <param name="PaidAmount">With <see cref="PortalDeliveryPaid.Partly"/>.</param>
/// <param name="DueDate">Empty: the supplier's days to pay, if any.</param>
public sealed record PortalDelivery(Guid Id, Guid StoreId, string? Supplier, string? Reference, string? Notes, IReadOnlyList<PortalReceiveLine> Lines,
    PortalDeliveryPaid Paid = PortalDeliveryPaid.InFull, decimal? PaidAmount = null, DateOnly? DueDate = null);

public enum PortalCorrectionKind
{
    Add = 1,
    TakeOut = 2,

    /// <summary>The shelf was counted: the stock moves by the difference with what the page showed.</summary>
    Counted = 3,
}

/// <param name="Shown">The stock the page showed when the owner counted.</param>
public sealed record PortalCorrection(Guid Id, Guid StoreId, Guid ProductId, PortalCorrectionKind Kind, Guid UnitId, decimal Quantity, decimal Shown,
    AdjustmentReason? Reason, string? Notes);

public sealed record PortalOpening(Guid StoreId, decimal Quantity, decimal UnitCost);

/// <summary>
/// The owner receives deliveries and corrects stock on the portal, for the store they pick (docs/SPRINT-23.md). The rules are the
/// tills' own (InventoryHandler); the changes join the store's numbered stock log, so every till of the store gets them.
/// </summary>
public sealed class PortalStockHandler(IPortalStockStore stock, IPortalCatalogStore catalog, IPortalQueries queries, IPortalAuditLog audit, IClock clock,
    IAccountStore accounts, PortalItemFilters filters, PortalPayablesHandler payables)
{
    public const int PageSize = 50;
    public const int HistoryShown = 30;
    public const int DocumentsShown = 50;
    public const int MaxLines = 200;
    public const int MaxRemark = 120;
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

        var (rows, total) = await stock.ItemsAsync(actor.TenantId, store.Id, query, lowOnly, (page - 1) * PageSize, PageSize, ct);
        return new PortalStockView(stores, store, rows, total, page, PageSize, choices, lowOnly);
    }

    public async Task<PortalStockItemView> ItemAsync(PortalActor actor, Guid storeId, Guid productId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var store = await StoreAsync(actor, storeId, ct);
        var item = await stock.ItemAsync(actor.TenantId, storeId, productId, ct) ?? throw new PortalNotFoundException("This stock item is not in your business.");
        var product = await ProductAsync(actor, productId, ct);
        var codes = await catalog.UnitsAsync(actor.TenantId, ct);
        return new PortalStockItemView(store, item, HasSerials(product), Units(product).Select(u => new PortalUnitChoice(u.UnitId, codes.GetValueOrDefault(u.UnitId, "?"), u.Factor)).ToList(),
            await stock.HistoryAsync(actor.TenantId, storeId, productId, HistoryShown, ct), await CountWarningsAsync(actor, storeId, ct));
    }

    /// <summary>A till that has not been in touch may hold sales the server doesn't know, and a count would take them off twice.</summary>
    internal async Task<IReadOnlyList<string>> CountWarningsAsync(PortalActor actor, Guid storeId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return (await queries.DevicesAsync(actor.TenantId, ct)).Where(d => d.StoreId == storeId && !d.IsBlocked)
            .Where(d => d.Waiting > 0 || d.LastSyncAt is not { } seen || now - seen > StockFreshnessHandler.TillSilent)
            .Select(d => d.Name).ToList();
    }

    public async Task<PortalReceiveForm> ReceiveFormAsync(PortalActor actor, CancellationToken ct = default)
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
        var choices = Choices(products, await catalog.UnitsAsync(actor.TenantId, ct), active);
        var used = choices.Select(c => c.CategoryId).ToHashSet();
        return new PortalReceiveForm(await queries.StoresAsync(actor.TenantId, ct), choices, suppliers,
            (await catalog.CategoriesAsync(actor.TenantId, ct)).Where(c => used.Contains(c.Id)).ToList(), PortalItemFilters.Services(active),
            products.Where(p => HasSerials(p.Product)).Select(p => new PortalCounterItem(p.Product.Name, [.. p.Product.Barcodes.Select(b => b.Code), p.Product.Sku])).ToList());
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
        var choices = Choices(products, units.ToDictionary(u => u.Key, u => u.Value.Code), BusinessArea.All);
        var lines = new List<PortalStockLinePost>();
        foreach (var line in input.Lines)
        {
            var (product, unit) = Find(line.Item, products, choices);
            if (HasSerials(product.Product))
            {
                throw new PortalCatalogException($"{product.Product.Name} has serial numbers. Receive it on a counter, where they are scanned.");
            }

            CheckCost(line.UnitCost, product.Product.Name);
            var factor = Units(product.Product).First(u => u.UnitId == unit).Factor;
            var delta = InBase(product.Product.Name, line.Quantity, unit, factor, units);
            lines.Add(new PortalStockLinePost(Guid.CreateVersion7(), product.Id, product.Product.Name, nameof(StockMovementType.Receipt), delta, unit, line.Quantity,
                new Money(line.UnitCost / factor).Amount, Remark: Clean(line.Remark, MaxRemark, "remark")));
        }

        return await PostAsync(actor, store, new PortalStockPost(input.Id, actor.TenantId, store.Id, actor.UserId, nameof(StockDocumentType.Delivery),
            Clean(input.Supplier, 100, "supplier"), Clean(input.Reference, 60, "reference"), null, Clean(input.Notes, 300, "note"), lines,
            Owed: await payables.OwedAsync(actor, store, input, ct)), "stock.received", ct);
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

        if (HasSerials(product))
        {
            throw new PortalCatalogException($"{product.Name} has serial numbers. Correct its stock on a counter, where they are scanned.");
        }

        var factor = Units(product).Where(u => u.UnitId == input.UnitId).Select(u => (decimal?)u.Factor).FirstOrDefault()
                     ?? throw new PortalCatalogException("Choose one of the item's units.");
        var units = await UnitInfoAsync(actor, ct);
        var counted = input.Kind == PortalCorrectionKind.Counted;
        var amount = InBase(product.Name, input.Quantity, input.UnitId, factor, units, zeroAllowed: counted);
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

        var type = counted ? StockMovementType.CountVariance : delta > 0 ? StockMovementType.AdjustmentIn : StockMovementType.AdjustmentOut;
        var why = counted ? null : input.Reason.ToString();
        var line = new PortalStockLinePost(Guid.CreateVersion7(), input.ProductId, product.Name, type.ToString(), delta, counted ? product.BaseUnitId : input.UnitId,
            counted ? Math.Abs(delta) : input.Quantity, null, why);
        return await PostAsync(actor, store, new PortalStockPost(input.Id, actor.TenantId, store.Id, actor.UserId,
            counted ? nameof(StockDocumentType.Count) : nameof(StockDocumentType.Adjustment), null, null, why, Clean(input.Notes, 300, "note"), [line]), "stock.corrected", ct);
    }

    /// <summary>The first stock of a product just added on the portal, per store.</summary>
    internal async Task OpenAsync(PortalActor actor, Guid productId, IReadOnlyList<PortalOpening> openings, CancellationToken ct)
    {
        var product = await ProductAsync(actor, productId, ct);
        foreach (var o in openings)
        {
            var store = await StoreAsync(actor, o.StoreId, ct);
            // The same form sent twice gives the same document id, so it counts once.
            var id = SeedIds.For(actor.TenantId, $"portal-opening:{productId:N}:{o.StoreId:N}");
            await PostAsync(actor, store, new PortalStockPost(id, actor.TenantId, store.Id, actor.UserId, nameof(StockDocumentType.Opening), null, null, null, null,
                [new PortalStockLinePost(Guid.CreateVersion7(), productId, product.Name, nameof(StockMovementType.Opening), o.Quantity, product.BaseUnitId, o.Quantity,
                    new Money(o.UnitCost).Amount)], OnlyWithoutHistory: true), "stock.opened", ct);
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

    public async Task SetLevelAsync(PortalActor actor, Guid storeId, Guid productId, decimal level, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var store = await StoreAsync(actor, storeId, ct);
        var item = await stock.ItemAsync(actor.TenantId, storeId, productId, ct) ?? throw new PortalNotFoundException("This stock item is not in your business.");
        if (level is < 0 or > MaxQuantity || decimal.Round(level, 4) != level)
        {
            throw new PortalCatalogException("Type a low-stock level of zero or more.");
        }

        if (level == item.ReorderLevel)
        {
            return;
        }

        await stock.SetLevelAsync(actor.TenantId, storeId, productId, level, clock.UtcNow, ct);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "stock.level_set", $"{store.Code}: {item.Sku} {item.Name}: {Num(item.ReorderLevel)} to {Num(level)}", ct);
    }

    public Task<IReadOnlyList<PortalStockDocument>> DocumentsAsync(PortalActor actor, Guid? storeId, CancellationToken ct = default) =>
        stock.DocumentsAsync(actor.TenantId, storeId, DocumentsShown, ct);

    public async Task<(PortalStockDocument Document, PortalStore Store, IReadOnlyList<PortalStockDocumentLine> Lines)> DocumentAsync(PortalActor actor, Guid id,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (doc, lines) = await stock.DocumentAsync(actor.TenantId, id, ct) ?? throw new PortalNotFoundException("This record is not in your business.");
        return (doc, await StoreAsync(actor, doc.StoreId, ct), lines);
    }

    /// <summary>Takes a portal document back with opposite stock changes; the original stays (nothing is ever deleted).</summary>
    public async Task<string> CancelAsync(PortalActor actor, Guid id, CancellationToken ct = default)
    {
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        var (doc, store, lines) = await DocumentAsync(actor, id, ct);
        if (doc.ReversalOfId is not null)
        {
            throw new PortalCatalogException("A cancellation can't be cancelled. Enter it again instead.");
        }

        if (doc.ReversedBy is not null)
        {
            throw new PortalCatalogException($"{doc.Number} was already cancelled by {doc.ReversedBy}.");
        }

        return await PostAsync(actor, store, new PortalStockPost(Guid.CreateVersion7(), actor.TenantId, store.Id, actor.UserId, doc.Type, doc.Supplier, doc.Reference,
            doc.Reason, $"Cancels {doc.Number}", lines.Select(l => new PortalStockLinePost(Guid.CreateVersion7(), l.ProductId, l.Name, l.Type, -l.Delta,
                l.UnitId ?? Guid.Empty, l.QuantityEntered ?? Math.Abs(l.Delta), l.UnitCost, doc.Reason, l.MovementId)).ToList(), doc.Id,
            Owed: await payables.TakenBackAsync(actor, doc, ct)), "stock.cancelled", ct);
    }

    private async Task<string> PostAsync(PortalActor actor, PortalStore store, PortalStockPost post, string action, CancellationToken ct)
    {
        if (post.Id == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and retry.");
        }

        var posted = await stock.PostAsync(post, clock.UtcNow, ct);
        if (posted.Problem is { } problem)
        {
            throw new PortalCatalogException(problem);
        }

        if (!posted.AlreadyPosted)
        {
            await audit.WriteAsync(actor.TenantId, actor.UserId, action, Cut($"{store.Code} {posted.Number}: " + string.Join("; ",
                post.Lines.Select(l => $"{l.ProductName} {(l.Delta > 0 ? "+" : string.Empty)}{Num(l.Delta)}")
                    .Prepend(post.Owed is { Count: > 0 } owed ? $"owed to the supplier {Num(owed.Sum(o => o.Amount))}" : null).OfType<string>()), 900), ct);
        }

        return posted.Number!;
    }

    /// <summary>What was typed or scanned on the lines of a transfer, as items in their units.</summary>
    internal async Task<IReadOnlyList<StockTransferLine>> TransferLinesAsync(PortalActor actor, IReadOnlyList<PortalTransferLine> lines, CancellationToken ct)
    {
        var products = await StockProductsAsync(actor, ct);
        var units = await UnitInfoAsync(actor, ct);
        var choices = Choices(products, units.ToDictionary(u => u.Key, u => u.Value.Code), BusinessArea.All);
        return lines.Select(line =>
        {
            var (product, unit) = Find(line.Item, products, choices);
            var p = product.Product;
            if (HasSerials(p))
            {
                throw new PortalCatalogException($"{p.Name} has serial numbers. Send it from a counter, where they are scanned.");
            }

            var factor = Units(p).First(u => u.UnitId == unit).Factor;
            var quantity = InBase(p.Name, line.Quantity, unit, factor, units);
            return new StockTransferLine(product.Id, p.Sku, p.Name, unit, units.GetValueOrDefault(unit)?.Code ?? "?", new Quantity(factor),
                units.GetValueOrDefault(p.BaseUnitId)?.Code ?? "?", new Quantity(quantity), Money.Zero);
        }).ToList();
    }

    private async Task<PortalStore> StoreAsync(PortalActor actor, Guid storeId, CancellationToken ct) =>
        (await queries.StoresAsync(actor.TenantId, ct)).FirstOrDefault(s => s.Id == storeId) ?? throw new PortalNotFoundException("That branch is not in your business.");

    private async Task<RemoteProduct> ProductAsync(PortalActor actor, Guid id, CancellationToken ct)
    {
        var found = await catalog.ProductAsync(actor.TenantId, id, ct) ?? throw new PortalNotFoundException("This product is not in your business.");
        using var doc = JsonDocument.Parse(found.PayloadJson);
        return ProductPayload.Read(doc.RootElement) ?? throw new PortalCatalogException("This product's record is incomplete. Save it once on a counter.");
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

    private static List<PortalReceiveChoice> Choices(IReadOnlyList<StockProduct> products, IReadOnlyDictionary<Guid, string> codes, BusinessArea active) =>
        products.Where(p => !HasSerials(p.Product)).SelectMany(p => Units(p.Product).Select(u =>
        {
            var unit = codes.GetValueOrDefault(u.UnitId, "?");
            var holds = u.UnitId == p.Product.BaseUnitId ? unit : $"{unit} of {Num(u.Factor)} {codes.GetValueOrDefault(p.Product.BaseUnitId, "?")}";
            return new PortalReceiveChoice(p.Id, u.UnitId, $"{p.Product.Name} · {holds} · {p.Product.Sku}", p.Product.CategoryId,
                (p.Areas & active) == 0 ? active : p.Areas & active,
                [.. p.Product.Barcodes.Where(b => b.UnitId == u.UnitId).Select(b => b.Code), .. Units(p.Product).Count() == 1 ? [p.Product.Sku] : Array.Empty<string>()])
            {
                Factor = u.Factor, UnitCode = unit, BaseUnitCode = codes.GetValueOrDefault(p.Product.BaseUnitId, "?"),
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

    private static bool HasSerials(RemoteProduct p) => p.Gadget is { Serials: not SerialTracking.None };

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
            throw new PortalCatalogException(unit.DecimalPlaces == 0 ? $"{name}: {unit.Code} is counted in whole numbers." : $"{name}: {unit.Code} allows at most {unit.DecimalPlaces} decimals.");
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
