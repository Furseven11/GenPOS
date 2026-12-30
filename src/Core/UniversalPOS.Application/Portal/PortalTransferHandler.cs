using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Portal;

/// <param name="CanChange">The plan has central management; otherwise the pages only show.</param>
/// <param name="Moves">Transfers between two services of one branch that were made here, newest first.</param>
/// <param name="Services">What the business sells; empty with one service.</param>
public sealed record PortalTransferList(IReadOnlyList<PortalStore> Stores, PortalStore? Store, bool OpenOnly, IReadOnlyList<PortalTransferRow> Rows, bool CanChange,
    IReadOnlyList<PortalStockDocument> Moves, IReadOnlyList<PortalAreaChoice> Services);

/// <summary>What the sending branch can send: only what it has in stock.</summary>
/// <param name="InStock">By the choice's label, in its own unit, such as "4 SACK (100 KG)".</param>
/// <param name="Units">The units with serial numbers it can send.</param>
public sealed record PortalTransferForm(IReadOnlyList<PortalStore> Stores, PortalStore? From, PortalReceiveForm Items, IReadOnlyDictionary<string, string> InStock,
    IReadOnlyList<PortalSerialUnit> Units)
{
    /// <summary>The service they leave.</summary>
    public BusinessArea? Service { get; init; }

    /// <summary>In base units, by product and service: what a transfer to another service leaves on both sides.</summary>
    public IReadOnlyDictionary<(Guid ProductId, BusinessArea Service), decimal> OnHand { get; init; } = new Dictionary<(Guid, BusinessArea), decimal>();
}

/// <param name="Item">A label of the list, a barcode, an SKU or the exact name.</param>
/// <param name="Quantity">Empty only with serial numbers: then it is as many as those.</param>
/// <param name="Serials">As typed, one unit per row (<see cref="PortalSerials.Read"/>).</param>
public sealed record PortalTransferLine(string Item, decimal? Quantity, string? Serials = null);

/// <param name="Id">Made with the form: sending the same form twice sends the goods once.</param>
/// <param name="Service">The service it leaves; at the other branch it goes into the same one (docs/SPRINT-39.md).</param>
public sealed record PortalTransferNew(Guid Id, Guid FromStoreId, Guid ToStoreId, string? Notes, IReadOnlyList<PortalTransferLine> Lines, BusinessArea? Service = null);

/// <param name="InBaseUnit">Typed in the item's base unit (KG), otherwise in the unit it was sent in (SACK).</param>
/// <param name="Serials">Which units, when the line has serial numbers; they are part of the quantity.</param>
public sealed record PortalTransferQuantity(int LineNumber, decimal Quantity, bool InBaseUnit, IReadOnlyList<string>? Serials = null);

/// <param name="Id">The step's own id, made with the form.</param>
/// <param name="MoreComing">Receiving: the rest is coming in another trip.</param>
public sealed record PortalTransferCount(Guid Id, Guid TransferId, IReadOnlyList<PortalTransferQuantity> Lines, bool MoreComing = false, string? Note = null);

/// <param name="Zone">Of the sending branch.</param>
/// <param name="Silent">Counters of the receiving branch that have not synced lately: one of them may have received it already.</param>
public sealed record PortalTransferView(StockTransfer Transfer, string? TimeZone, bool Late, bool MadeHere, bool CanChange, IReadOnlyList<string> Silent)
{
    public bool CanReceive => CanChange && Transfer.CanReceive;

    public bool CanSettle => CanChange && Transfer.Status == StockTransferStatus.Difference;

    /// <summary>A counter puts its own goods back when it cancels, so only that counter can.</summary>
    public bool CanCancel => CanChange && MadeHere && Transfer.Status == StockTransferStatus.OnTheWay && Transfer.Entries.Count == 0;

    public bool CanTakeBack(StockTransferEntry e) => CanChange && Transfer.Problem != StockTransferProblem.None
        && e.Type == StockTransferEntryType.Receipt && !Transfer.IsReversed(e);
}

/// <summary>
/// The owner sends stock from one branch to another on the portal, receives it, and settles what is missing (docs/SPRINT-37.md).
/// The rules are the counters' own (<see cref="StockTransfer"/>). The records are the counters' records too: in place of the device
/// and the person they name the branch itself, as the shared stock does for every change made on the portal.
/// </summary>
public sealed class PortalTransferHandler(IPortalTransferStore store, IPortalReportQueries reports, IPortalQueries queries, IPortalCatalogStore catalog,
    IPortalAuditLog audit, IClock clock, IAccountStore accounts, PortalStockHandler stock, PortalItemFilters filters)
{
    /// <summary>Who did it, as the counters and the slip show it.</summary>
    public const string By = "Owner portal";

    public const int MaxLines = StockTransfer.MaxLines;

    public async Task<PortalTransferList> ListAsync(PortalActor actor, Guid? storeId, bool openOnly, BusinessArea? service = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        var one = stores.FirstOrDefault(s => s.Id == storeId);
        var now = clock.UtcNow;
        var rows = PortalTransfers.Fold(await reports.TransfersAsync(actor.TenantId, one?.Id, now - PortalTransfers.LookBack, ct), now);
        var active = await filters.ActiveAsync(actor, ct);
        var services = PortalItemFilters.Services(active);
        var place = services.Any(s => s.Area == service) ? service : null;
        var moves = services.Count == 0 || openOnly ? [] : (await stock.DocumentsAsync(actor, one?.Id, place, ct)).Where(d => d.ToService is not null).ToList();
        return new PortalTransferList(stores, one, openOnly, rows.Where(r => (!openOnly || r.IsOpen) && (place is null || r.Service is null || r.Service == place)).ToList(),
            await CanChangeAsync(actor, ct), moves, services);
    }

    /// <param name="fromId">Null: the page first asks which branch sends.</param>
    public async Task<PortalTransferForm> FormAsync(PortalActor actor, Guid? fromId, BusinessArea? service, CancellationToken ct = default)
    {
        var items = await stock.ReceiveFormAsync(actor, ct: ct);
        var from = items.Stores.FirstOrDefault(s => s.Id == fromId) ?? (items.Stores.Count == 1 ? items.Stores[0] : null);
        if (from is null)
        {
            return new PortalTransferForm(items.Stores, null, items with { Choices = [] }, new Dictionary<string, string>(), []);
        }

        var places = await filters.PlacesAsync(actor, ct);
        var all = await store.OnHandAsync(actor.TenantId, from.Id, ct);
        var here = all.Where(s => s.Key.Service == places.Of(s.Key.ProductId, service))
            .ToDictionary(s => s.Key.ProductId, s => s.Value);
        var choices = items.Choices.Where(c => here.GetValueOrDefault(c.ProductId) is { OnHand: > 0 }).ToList();
        var used = choices.Select(c => c.CategoryId).ToHashSet();
        return new PortalTransferForm(items.Stores, from, items with { Choices = choices, Categories = items.Categories.Where(c => used.Contains(c.Id)).ToList() },
            choices.DistinctBy(c => c.Label).ToDictionary(c => c.Label,
                c => StockTransferQueries.QuantityText(here[c.ProductId].OnHand, c.Factor, c.UnitCode, c.BaseUnitCode, CultureInfo.InvariantCulture)),
            choices.Any(c => c.Serials != SerialTracking.None) ? (await stock.InStockAsync(actor, from, null, ct)).Where(u => u.State == SerialState.InStock).ToList() : [])
        {
            Service = places.Checked(service), OnHand = all.ToDictionary(s => s.Key, s => s.Value.OnHand),
        };
    }

    public async Task<PortalTransferView> GetAsync(PortalActor actor, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = clock.UtcNow;
        var t = PortalTransfers.Build(await store.LogAsync(actor.TenantId, id, ct), now) ?? throw NotHere();
        return new PortalTransferView(t, (await queries.StoresAsync(actor.TenantId, ct)).FirstOrDefault(s => s.Id == t.FromBranchId)?.TimeZone, PortalTransfers.IsLate(t, now),
            MadeHere(t), await CanChangeAsync(actor, ct),
            t.CanReceive ? await stock.CountWarningsAsync(actor, t.ToBranchId, ct) : []);
    }

    /// <summary>The goods leave the sending branch's stock now, at its average cost.</summary>
    public async Task SendAsync(PortalActor actor, PortalTransferNew input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        CheckId(input.Id);
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        PortalStore Branch(Guid id, string what) => stores.FirstOrDefault(s => s.Id == id) ?? throw new PortalCatalogException($"Choose the branch {what}.");
        var (from, to) = (Branch(input.FromStoreId, "that sends"), Branch(input.ToStoreId, "to send to"));
        if (input.Lines.Count == 0)
        {
            throw new PortalCatalogException("Add at least one item.");
        }

        var lines = await stock.TransferLinesAsync(actor, from, to, input.Lines, ct);
        var places = await filters.PlacesAsync(actor, ct);
        var service = places.Checked(input.Service);
        BusinessArea At(Guid product) => places.Of(product, service);
        var now = clock.UtcNow;
        StockTransfer? sent = null;
        var saved = await store.SaveAsync(actor.TenantId, input.Id, input.Id, from.Id, state => Rule(() =>
        {
            var transfer = new StockTransfer(input.Id, actor.TenantId, from.Id, from.Id, now, from.Id);
            transfer.SetDraft(to.Id, from.Name, to.Name, input.Notes, lines, now, service);
            foreach (var item in transfer.Lines.GroupBy(l => l.ProductId))
            {
                Enough(state, At(item.Key), item.First(), item.Sum(l => l.QuantityInBase.Value), from.Name);
            }

            transfer.MarkSent(string.Create(CultureInfo.InvariantCulture, $"{StockTransferHandler.NumberPrefix}-WEB-{state.SentHere + 1:000000}"),
                transfer.Lines.ToDictionary(l => l.LineNumber, l => new Money(state.Stock[(l.ProductId, At(l.ProductId))].AverageCost)), now, from.Id, By, null);
            var movements = transfer.Lines.Select(l => Movement(transfer, l, from.Id, At(l.ProductId), StockMovementType.TransferOut, -l.QuantityInBase, now)).ToList();
            sent = transfer;
            return new PortalTransferStep(new CloudTransferEvent(transfer.Id, transfer.Id, actor.TenantId, from.Id, to.Id, StockTransferApplier.SentKind, null, from.Id,
                JsonSerializer.Serialize(TransferSentPayload.From(transfer, movements), TransferEntryPayload.Json), now, now), movements,
                Units(transfer, from.Id, transfer.Lines.SelectMany(l => Changes(l, l.Serials, SerialEntryType.TransferOut, PortalSerialNeeds.InStockHere, to.Name))));
        }), ct);
        if (saved)
        {
            await AuditAsync(actor, "stock.transfer_sent", sent!, sent!.Lines.Select(l => (l, l.QuantityInBase.Value)), ct);
        }
    }

    /// <summary>The receiving branch counts goods into its stock, at the cost they left with.</summary>
    public Task ReceiveAsync(PortalActor actor, PortalTransferCount input, CancellationToken ct = default) =>
        StepAsync(actor, input, StockTransferEntryType.Receipt, t => t.ToBranchId, (t, lines) => t.CheckReceipt(lines, input.MoreComing), StockMovementType.TransferIn, "stock.transfer_received", ct);

    /// <summary>Missing goods: they never left (<paramref name="putBack"/>), or the sending branch carries the loss.</summary>
    public Task SettleAsync(PortalActor actor, PortalTransferCount input, bool putBack, CancellationToken ct = default) =>
        StepAsync(actor, input, putBack ? StockTransferEntryType.PutBack : StockTransferEntryType.Loss, t => t.FromBranchId, (t, lines) => t.CheckSettlement(lines),
            putBack ? StockMovementType.TransferBack : null, putBack ? "stock.transfer_put_back" : "stock.transfer_loss", ct);

    /// <summary>Calls off a transfer that was sent here, before anybody received it; the goods are back in stock.</summary>
    public Task CancelAsync(PortalActor actor, Guid transferId, Guid entryId, CancellationToken ct = default) =>
        StepAsync(actor, new PortalTransferCount(entryId, transferId, []), StockTransferEntryType.Cancellation, t => t.FromBranchId, (t, _) =>
        {
            t.CheckCancel();
            if (!MadeHere(t))
            {
                throw new PortalCatalogException($"This transfer was sent from a counter of {t.FromStoreName}. Cancel it there, so the counter puts its goods back.");
            }
        }, StockMovementType.TransferBack, "stock.transfer_cancelled", ct);

    /// <summary>Takes back one of two receipts of the same goods. Only for a flagged transfer.</summary>
    public Task TakeBackAsync(PortalActor actor, Guid transferId, Guid receiptId, Guid entryId, CancellationToken ct = default) =>
        StepAsync(actor, new PortalTransferCount(entryId, transferId, []), StockTransferEntryType.ReceiptReversal, t => t.ToBranchId, (t, _) => t.CheckReceiptReversal(receiptId),
            StockMovementType.TransferIn, "stock.transfer_receipt_reversed", ct, receiptId);

    /// <param name="branch">Whose step it is; only this branch's stock can change.</param>
    /// <param name="movement">How the stock changes; null when it doesn't.</param>
    private async Task StepAsync(PortalActor actor, PortalTransferCount input, StockTransferEntryType type, Func<StockTransfer, Guid> branch,
        Action<StockTransfer, IReadOnlyCollection<StockTransferEntryLine>> check, StockMovementType? movement, string action, CancellationToken ct, Guid? receiptId = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        CheckId(input.Id);
        var known = PortalTransfers.Build(await store.LogAsync(actor.TenantId, input.TransferId, ct), clock.UtcNow) ?? throw NotHere();
        var at = branch(known); // the branches of a transfer never change
        // The service it left, unless that one is off at this branch: then each item's own.
        var open = (await PortalBusinesses.ActiveAsync(accounts, actor.TenantId, await queries.StoresAsync(actor.TenantId, ct), clock.UtcNow, ct)).GetValueOrDefault(at, BusinessArea.All);
        var places = new PortalPlaces(open, (await filters.PlacesAsync(actor, ct)).Products);
        var arrives = movement is not null && type != StockTransferEntryType.ReceiptReversal;
        BusinessArea At(Guid product) => arrives ? places.Receives(product, known.Area) : places.Of(product, known.Area);
        if (arrives)
        {
            await stock.UseInAsync(actor, places, known.Lines.Select(l => (l.ProductId, At(l.ProductId))), ct);
        }

        var units = (await PortalUnit.ListAsync(catalog, actor.TenantId, ct)).DistinctBy(u => u.Code).ToDictionary(u => u.Code, u => u.DecimalPlaces);
        var now = clock.UtcNow;
        StockTransfer? after = null;
        StockTransferEntry? entry = null;
        var saved = await store.SaveAsync(actor.TenantId, input.TransferId, input.Id, at, state => Rule(() =>
        {
            if (state.Waiting)
            {
                throw new PortalCatalogException("A counter has just sent something about this transfer. Open it again in a moment.");
            }

            var t = PortalTransfers.Build(state.Log, now) ?? throw NotHere();
            var counted = input.Lines.Select(l => Count(t, l, units)).ToList();
            check(t, counted);
            IReadOnlyList<StockTransferEntryLine> lines = type switch
            {
                StockTransferEntryType.Cancellation => [],
                StockTransferEntryType.ReceiptReversal => t.Entries.First(e => e.Id == receiptId).Lines.Select(l => new StockTransferEntryLine(l.LineNumber, l.QuantityInBase, l.Serials)).ToList(),
                _ => counted,
            };
            var serials = Units(t, at, Moved(t, type, receiptId, lines));
            entry = new StockTransferEntry(input.Id, type, at, at, at, By, null, input.MoreComing, receiptId, input.Note, now, lines);
            t.Apply(entry, now);
            after = t;
            var moved = type == StockTransferEntryType.Cancellation ? t.Lines.Select(l => (Line: l, l.QuantityInBase)).ToList()
                : entry.Lines.Select(l => (Line: t.Lines.First(x => x.LineNumber == l.LineNumber), l.QuantityInBase)).ToList();
            if (type == StockTransferEntryType.ReceiptReversal)
            {
                foreach (var item in moved.GroupBy(m => m.Line.ProductId))
                {
                    Enough(state, At(item.Key), item.First().Line, item.Sum(m => m.QuantityInBase.Value), t.ToStoreName);
                }
            }

            var movements = movement is not { } kind ? []
                : moved.Select(m => Movement(t, m.Line, at, At(m.Line.ProductId), kind, type == StockTransferEntryType.ReceiptReversal ? -m.QuantityInBase : m.QuantityInBase, now)).ToList();
            return new PortalTransferStep(new CloudTransferEvent(entry.Id, t.Id, actor.TenantId, t.FromBranchId, t.ToBranchId, StockTransferApplier.EntryKind, type.ToString(), at,
                JsonSerializer.Serialize(TransferEntryPayload.From(t, entry, movements), TransferEntryPayload.Json), now, now), movements, serials);
        }), ct);
        if (saved)
        {
            await AuditAsync(actor, action, after!, entry!.Lines.Select(l => (after!.Lines.First(x => x.LineNumber == l.LineNumber), l.QuantityInBase.Value)), ct);
        }
    }

    /// <summary>What a step means for the units with serial numbers, as on a counter (StockTransferHandler).</summary>
    private static IEnumerable<PortalSerialChange> Moved(StockTransfer t, StockTransferEntryType type, Guid? receiptId, IReadOnlyList<StockTransferEntryLine> lines)
    {
        if (type == StockTransferEntryType.Cancellation)
        {
            return t.Lines.SelectMany(l => Changes(l, l.Serials, SerialEntryType.TransferBack, PortalSerialNeeds.Away, t.ToStoreName, "Transfer cancelled"));
        }

        return lines.SelectMany(got =>
        {
            var line = t.Lines.First(l => l.LineNumber == got.LineNumber);
            return type switch
            {
                StockTransferEntryType.Receipt => Changes(line, got.Serials, SerialEntryType.TransferIn, PortalSerialNeeds.NotInStockHere, t.FromStoreName),
                StockTransferEntryType.PutBack => Changes(line, got.Serials, SerialEntryType.TransferBack, PortalSerialNeeds.Away, t.ToStoreName),
                StockTransferEntryType.Loss => Changes(line, got.Serials, SerialEntryType.Removed, PortalSerialNeeds.Away, t.ToStoreName, "Lost in transfer"),
                _ => Changes(line, t.SerialsOnlyIn(t.Entries.First(e => e.Id == receiptId), line.LineNumber), SerialEntryType.Removed, PortalSerialNeeds.InStockHere, t.FromStoreName, "Receipt taken back"),
            };
        });
    }

    private static IEnumerable<PortalSerialChange> Changes(StockTransferLine line, IEnumerable<string> units, SerialEntryType type, PortalSerialNeeds needs, string? otherStore,
        string? note = null) =>
        units.Select(s => new PortalSerialChange(line.ProductId, line.Sku, line.ProductName, GadgetSales.Split(s), type, needs, otherStore, note));

    private static PortalSerialWrite Units(StockTransfer t, Guid branchId, IEnumerable<PortalSerialChange> changes) => new(branchId, changes.ToList(), t.Id, t.Number);

    /// <summary>Which units a line is about: the ones chosen, or all that are open when the whole line is.</summary>
    private static StockTransferEntryLine Named(StockTransfer t, StockTransferLine line, Quantity quantity, IReadOnlyList<string>? chosen)
    {
        var open = t.SerialsOpen(line.LineNumber);
        if (open.Count == 0)
        {
            return new StockTransferEntryLine(line.LineNumber, quantity);
        }

        var given = (chosen ?? []).Distinct().ToList();
        var units = given.Count == 0 && quantity >= line.Open ? open
            : given.Select(s => open.FirstOrDefault(o => o == s) ?? throw new PortalCatalogException($"{line.ProductName}: {GadgetSales.Split(s).Display} was already counted. Look at the list again.")).ToList();
        var without = Math.Max(0, line.Open.Value - open.Count);
        return units.Count <= quantity.Value && units.Count >= quantity.Value - without ? new StockTransferEntryLine(line.LineNumber, quantity, units)
            : throw new PortalCatalogException($"{line.ProductName}: tick the serial number of each unit counted.");
    }

    private static StockTransferEntryLine Count(StockTransfer t, PortalTransferQuantity typed, Dictionary<string, int> units)
    {
        var line = t.Lines.FirstOrDefault(l => l.LineNumber == typed.LineNumber) ?? throw new PortalCatalogException("The item is not on this transfer.");
        var quantity = new Quantity(typed.InBaseUnit ? typed.Quantity : typed.Quantity * line.UnitSize.Value);
        var places = units.GetValueOrDefault(line.BaseUnitCode, 4);
        return decimal.Round(quantity.Value, places) == quantity.Value ? Named(t, line, quantity, typed.Serials)
            : throw new PortalCatalogException(places == 0 ? $"{line.ProductName}: {line.BaseUnitCode} is counted in whole numbers."
                : $"{line.ProductName}: {line.BaseUnitCode} allows at most {places} decimals.");
    }

    private static void Enough(PortalTransferState state, BusinessArea service, StockTransferLine line, decimal needed, string branch)
    {
        var onHand = state.Stock.GetValueOrDefault((line.ProductId, service))?.OnHand ?? 0;
        if (needed > onHand)
        {
            throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture,
                $"{line.ProductName}: only {onHand:#,0.####} {line.BaseUnitCode} in stock at {branch} now, so {needed:#,0.####} {line.BaseUnitCode} can't be taken out."));
        }
    }

    private static StockMovement Movement(StockTransfer t, StockTransferLine line, Guid branchId, BusinessArea service, StockMovementType type, Quantity delta, DateTimeOffset now) =>
        new(Guid.CreateVersion7(), t.TenantId, branchId, branchId, branchId, line.ProductId, service, type, delta, line.UnitId, line.InUnit(new Quantity(Math.Abs(delta.Value))),
            line.UnitCost, t.Id, null, null, now);

    /// <summary>Sent on the portal: the branch stands where a counter would.</summary>
    private static bool MadeHere(StockTransfer t) => t.FromDeviceId == t.FromBranchId;

    private async Task<bool> CanChangeAsync(PortalActor actor, CancellationToken ct) => PortalPlan.HasCentral(await accounts.ForTenantAsync(actor.TenantId, ct));

    private async Task AuditAsync(PortalActor actor, string action, StockTransfer t, IEnumerable<(StockTransferLine Line, decimal Quantity)> lines, CancellationToken ct)
    {
        var text = $"{t.Number}, {t.FromStoreName} to {t.ToStoreName}: " + string.Join("; ", lines.Select(l => string.Create(CultureInfo.InvariantCulture,
            $"{l.Line.ProductName} {l.Quantity:0.####} {l.Line.BaseUnitCode}")));
        await audit.WriteAsync(actor.TenantId, actor.UserId, action, text.Length <= 900 ? text : text[..900], ct);
    }

    private static void CheckId(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new PortalCatalogException("Open the page again and retry.");
        }
    }

    private static PortalNotFoundException NotHere() => new("This transfer is not in your business.");

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new PortalCatalogException(ex.Message);
        }
    }
}
