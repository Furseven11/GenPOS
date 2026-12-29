using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Portal;

/// <param name="CanChange">The plan has central management; otherwise the pages only show.</param>
public sealed record PortalTransferList(IReadOnlyList<PortalStore> Stores, PortalStore? Store, bool OpenOnly, IReadOnlyList<PortalTransferRow> Rows, bool CanChange);

/// <summary>What the sending branch can send: only what it has in stock.</summary>
/// <param name="InStock">By the choice's label, in its own unit, such as "4 SACK (100 KG)".</param>
public sealed record PortalTransferForm(IReadOnlyList<PortalStore> Stores, PortalStore? From, PortalReceiveForm Items, IReadOnlyDictionary<string, string> InStock);

/// <param name="Item">A label of the list, a barcode, an SKU or the exact name.</param>
public sealed record PortalTransferLine(string Item, decimal Quantity);

/// <param name="Id">Made with the form: sending the same form twice sends the goods once.</param>
public sealed record PortalTransferNew(Guid Id, Guid FromStoreId, Guid ToStoreId, string? Notes, IReadOnlyList<PortalTransferLine> Lines);

/// <param name="InBaseUnit">Typed in the item's base unit (KG), otherwise in the unit it was sent in (SACK).</param>
public sealed record PortalTransferQuantity(int LineNumber, decimal Quantity, bool InBaseUnit);

/// <param name="Id">The step's own id, made with the form.</param>
/// <param name="MoreComing">Receiving: the rest is coming in another trip.</param>
public sealed record PortalTransferCount(Guid Id, Guid TransferId, IReadOnlyList<PortalTransferQuantity> Lines, bool MoreComing = false, string? Note = null);

/// <param name="Zone">Of the sending branch.</param>
/// <param name="Silent">Counters of the receiving branch that have not synced lately: one of them may have received it already.</param>
public sealed record PortalTransferView(StockTransfer Transfer, string? TimeZone, bool Late, bool MadeHere, bool HasSerials, bool CanChange, IReadOnlyList<string> Silent)
{
    public bool CanReceive => CanChange && !HasSerials && Transfer.CanReceive;

    public bool CanSettle => CanChange && !HasSerials && Transfer.Status == StockTransferStatus.Difference;

    /// <summary>A counter puts its own goods back when it cancels, so only that counter can.</summary>
    public bool CanCancel => CanChange && MadeHere && Transfer.Status == StockTransferStatus.OnTheWay && Transfer.Entries.Count == 0;

    public bool CanTakeBack(StockTransferEntry e) => CanChange && !HasSerials && Transfer.Problem != StockTransferProblem.None
        && e.Type == StockTransferEntryType.Receipt && !Transfer.IsReversed(e);
}

/// <summary>
/// The owner sends stock from one branch to another on the portal, receives it, and settles what is missing (docs/SPRINT-37.md).
/// The rules are the counters' own (<see cref="StockTransfer"/>). The records are the counters' records too: in place of the device
/// and the person they name the branch itself, as the shared stock does for every change made on the portal.
/// </summary>
public sealed class PortalTransferHandler(IPortalTransferStore store, IPortalReportQueries reports, IPortalQueries queries, IPortalCatalogStore catalog,
    IPortalAuditLog audit, IClock clock, IAccountStore accounts, PortalStockHandler stock)
{
    /// <summary>Who did it, as the counters and the slip show it.</summary>
    public const string By = "Owner portal";

    public const int MaxLines = StockTransfer.MaxLines;

    public async Task<PortalTransferList> ListAsync(PortalActor actor, Guid? storeId, bool openOnly, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var stores = await queries.StoresAsync(actor.TenantId, ct);
        var one = stores.FirstOrDefault(s => s.Id == storeId);
        var now = clock.UtcNow;
        var rows = PortalTransfers.Fold(await reports.TransfersAsync(actor.TenantId, one?.Id, now - PortalTransfers.LookBack, ct), now);
        return new PortalTransferList(stores, one, openOnly, openOnly ? rows.Where(r => r.IsOpen).ToList() : rows, await CanChangeAsync(actor, ct));
    }

    /// <param name="fromId">Null: the page first asks which branch sends.</param>
    public async Task<PortalTransferForm> FormAsync(PortalActor actor, Guid? fromId, CancellationToken ct = default)
    {
        var items = await stock.ReceiveFormAsync(actor, ct);
        var from = items.Stores.FirstOrDefault(s => s.Id == fromId);
        if (from is null)
        {
            return new PortalTransferForm(items.Stores, null, items with { Choices = [] }, new Dictionary<string, string>());
        }

        var here = await store.OnHandAsync(actor.TenantId, from.Id, ct);
        var choices = items.Choices.Where(c => here.GetValueOrDefault(c.ProductId) is { OnHand: > 0 }).ToList();
        var used = choices.Select(c => c.CategoryId).ToHashSet();
        return new PortalTransferForm(items.Stores, from, items with { Choices = choices, Categories = items.Categories.Where(c => used.Contains(c.Id)).ToList() },
            choices.DistinctBy(c => c.Label).ToDictionary(c => c.Label,
                c => StockTransferQueries.QuantityText(here[c.ProductId].OnHand, c.Factor, c.UnitCode, c.BaseUnitCode, CultureInfo.InvariantCulture)));
    }

    public async Task<PortalTransferView> GetAsync(PortalActor actor, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var now = clock.UtcNow;
        var t = PortalTransfers.Build(await store.LogAsync(actor.TenantId, id, ct), now) ?? throw NotHere();
        return new PortalTransferView(t, (await queries.StoresAsync(actor.TenantId, ct)).FirstOrDefault(s => s.Id == t.FromBranchId)?.TimeZone, PortalTransfers.IsLate(t, now),
            MadeHere(t), t.Lines.Any(l => l.Serials.Count > 0), await CanChangeAsync(actor, ct),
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

        var lines = await stock.TransferLinesAsync(actor, input.Lines, ct);
        var now = clock.UtcNow;
        StockTransfer? sent = null;
        var saved = await store.SaveAsync(actor.TenantId, input.Id, input.Id, from.Id, state => Rule(() =>
        {
            var transfer = new StockTransfer(input.Id, actor.TenantId, from.Id, from.Id, now, from.Id);
            transfer.SetDraft(to.Id, from.Name, to.Name, input.Notes, lines, now);
            foreach (var item in transfer.Lines.GroupBy(l => l.ProductId))
            {
                Enough(state, item.First(), item.Sum(l => l.QuantityInBase.Value), from.Name);
            }

            transfer.MarkSent(string.Create(CultureInfo.InvariantCulture, $"{StockTransferHandler.NumberPrefix}-WEB-{state.SentHere + 1:000000}"),
                transfer.Lines.ToDictionary(l => l.LineNumber, l => new Money(state.Stock[l.ProductId].AverageCost)), now, from.Id, By, null);
            var movements = transfer.Lines.Select(l => Movement(transfer, l, from.Id, StockMovementType.TransferOut, -l.QuantityInBase, now)).ToList();
            sent = transfer;
            return new PortalTransferStep(new CloudTransferEvent(transfer.Id, transfer.Id, actor.TenantId, from.Id, to.Id, StockTransferApplier.SentKind, null, from.Id,
                JsonSerializer.Serialize(TransferSentPayload.From(transfer, movements), TransferEntryPayload.Json), now, now), movements);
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
            if (t.Lines.FirstOrDefault(l => l.Serials.Count > 0) is { } tracked)
            {
                throw new PortalCatalogException($"{tracked.ProductName} has serial numbers. Do this on a counter, where they are scanned.");
            }

            var counted = input.Lines.Select(l => Count(t, l, units)).ToList();
            check(t, counted);
            var lines = type switch
            {
                StockTransferEntryType.Cancellation => [],
                StockTransferEntryType.ReceiptReversal => t.Entries.First(e => e.Id == receiptId).Lines.Select(l => new StockTransferEntryLine(l.LineNumber, l.QuantityInBase)).ToList(),
                _ => counted,
            };
            entry = new StockTransferEntry(input.Id, type, at, at, at, By, null, input.MoreComing, receiptId, input.Note, now, lines);
            t.Apply(entry, now);
            after = t;
            var moved = type == StockTransferEntryType.Cancellation ? t.Lines.Select(l => (Line: l, l.QuantityInBase)).ToList()
                : entry.Lines.Select(l => (Line: t.Lines.First(x => x.LineNumber == l.LineNumber), l.QuantityInBase)).ToList();
            if (type == StockTransferEntryType.ReceiptReversal)
            {
                foreach (var item in moved.GroupBy(m => m.Line.ProductId))
                {
                    Enough(state, item.First().Line, item.Sum(m => m.QuantityInBase.Value), t.ToStoreName);
                }
            }

            var movements = movement is not { } kind ? []
                : moved.Select(m => Movement(t, m.Line, at, kind, type == StockTransferEntryType.ReceiptReversal ? -m.QuantityInBase : m.QuantityInBase, now)).ToList();
            return new PortalTransferStep(new CloudTransferEvent(entry.Id, t.Id, actor.TenantId, t.FromBranchId, t.ToBranchId, StockTransferApplier.EntryKind, type.ToString(), at,
                JsonSerializer.Serialize(TransferEntryPayload.From(t, entry, movements), TransferEntryPayload.Json), now, now), movements);
        }), ct);
        if (saved)
        {
            await AuditAsync(actor, action, after!, entry!.Lines.Select(l => (after!.Lines.First(x => x.LineNumber == l.LineNumber), l.QuantityInBase.Value)), ct);
        }
    }

    private static StockTransferEntryLine Count(StockTransfer t, PortalTransferQuantity typed, Dictionary<string, int> units)
    {
        var line = t.Lines.FirstOrDefault(l => l.LineNumber == typed.LineNumber) ?? throw new PortalCatalogException("The item is not on this transfer.");
        var quantity = new Quantity(typed.InBaseUnit ? typed.Quantity : typed.Quantity * line.UnitSize.Value);
        var places = units.GetValueOrDefault(line.BaseUnitCode, 4);
        return decimal.Round(quantity.Value, places) == quantity.Value ? new StockTransferEntryLine(line.LineNumber, quantity)
            : throw new PortalCatalogException(places == 0 ? $"{line.ProductName}: {line.BaseUnitCode} is counted in whole numbers."
                : $"{line.ProductName}: {line.BaseUnitCode} allows at most {places} decimals.");
    }

    private static void Enough(PortalTransferState state, StockTransferLine line, decimal needed, string branch)
    {
        var onHand = state.Stock.GetValueOrDefault(line.ProductId)?.OnHand ?? 0;
        if (needed > onHand)
        {
            throw new PortalCatalogException(string.Create(CultureInfo.InvariantCulture,
                $"{line.ProductName}: only {onHand:#,0.####} {line.BaseUnitCode} in stock at {branch} now, so {needed:#,0.####} {line.BaseUnitCode} can't be taken out."));
        }
    }

    private static StockMovement Movement(StockTransfer t, StockTransferLine line, Guid branchId, StockMovementType type, Quantity delta, DateTimeOffset now) =>
        new(Guid.CreateVersion7(), t.TenantId, branchId, branchId, branchId, line.ProductId, type, delta, line.UnitId, line.InUnit(new Quantity(Math.Abs(delta.Value))),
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
