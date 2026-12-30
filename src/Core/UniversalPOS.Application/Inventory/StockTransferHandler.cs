using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Identity;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Inventory;

/// <param name="Serials">Serial numbers of the units sent (Sprint 14); may be fewer than units.</param>
public sealed record TransferLineInput(Guid ProductId, Guid UnitId, decimal Quantity, IReadOnlyList<string>? Serials = null);

/// <param name="Area">The service it is sent from; it goes into the same service there (docs/SPRINT-39.md).</param>
/// <summary>Creates the draft when <paramref name="TransferId"/> is null, replaces its contents, and sends it when <paramref name="Send"/> is set.</summary>
public sealed record EditStockTransferCommand(Guid? TransferId, Guid ToBranchId, string? Notes, IReadOnlyList<TransferLineInput> Lines, bool Send,
    Guid? ApprovalId = null, BusinessArea? Area = null);

/// <param name="Number">Set when the transfer was sent.</param>
public sealed record EditStockTransferResult(Guid TransferId, string? Number);

public sealed record DeleteTransferDraftCommand(Guid TransferId, Guid? ApprovalId = null);

public sealed record CancelStockTransferCommand(Guid TransferId, Guid? ApprovalId = null);

/// <param name="QuantityInBase">In the item's base unit.</param>
/// <param name="Serials">Which units, when not all of what is still open.</param>
public sealed record TransferQuantityInput(int LineNumber, decimal QuantityInBase, IReadOnlyList<string>? Serials = null);

/// <param name="MoreComing">The rest is coming in another trip; otherwise what is not counted is missing.</param>
public sealed record ReceiveStockTransferCommand(Guid TransferId, IReadOnlyList<TransferQuantityInput> Lines, bool MoreComing, string? Note = null,
    Guid? ApprovalId = null);

/// <summary>Missing goods: either they never left (<paramref name="PutBack"/>) or the sending store carries the loss.</summary>
public sealed record SettleStockTransferCommand(Guid TransferId, IReadOnlyList<TransferQuantityInput> Lines, bool PutBack, string? Note = null,
    Guid? ApprovalId = null);

public sealed record ReverseTransferReceiptCommand(Guid TransferId, Guid ReceiptId, Guid? ApprovalId = null);

/// <summary>
/// Stock transfers between the stores of one business (docs/SPRINT-13.md). Each device changes only its own stock: the sending
/// device takes the goods out, the receiving device counts them in. Every step writes the transfer, the stock movements, the
/// balances, the outbox event and the audit entry in one unit of work.
/// </summary>
public sealed class StockTransferHandler(
    IAuthorizationService authorization,
    IStockTransferRepository transfers,
    IStockRepository stock,
    IProductRepository products,
    IUnitRepository units,
    IBranchRepository branches,
    IUserRepository users,
    IDeviceCredentialVault vault,
    ICloudTransferApi cloud,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IOutboxQueries sentRecords,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock,
    Gadgets.SerialLedger serials,
    Catalog.BusinessAreas areas)
{
    public const string NumberPrefix = "TRF";

    public async Task<EditStockTransferResult> SaveAsync(EditStockTransferCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryTransfer, command.ApprovalId, cancellationToken);
        var existing = command.TransferId is { } id ? await SentHereAsync(actor, id, cancellationToken) : null;
        var now = clock.UtcNow;
        var stores = await branches.ListAsync(actor.TenantId, cancellationToken);
        var from = stores.First(b => b.Id == actor.BranchId);
        var to = stores.FirstOrDefault(b => b.Id == command.ToBranchId && b.Id != actor.BranchId && b.Status == Domain.Organization.BranchStatus.Active)
            ?? throw new ValidationException("Choose the branch to send to.");
        var transfer = existing ?? new StockTransfer(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, now, actor.UserId);
        var lines = await LinesAsync(actor, command.Lines, cancellationToken);
        Rule(() => transfer.SetDraft(to.Id, from.Name, to.Name, command.Notes, lines, now, command.Area));
        if (!command.Send)
        {
            await unitOfWork.ExecuteAsync(_ =>
            {
                if (existing is null)
                {
                    transfers.Add(transfer);
                }

                return Task.CompletedTask;
            }, cancellationToken);
            return new EditStockTransferResult(transfer.Id, null);
        }

        if (await vault.GetAsync(cancellationToken) is null)
        {
            throw new ValidationException("Link this device to the cloud account first: the other branch receives the transfer through it.");
        }

        Rule(transfer.Validate);
        await unitOfWork.ExecuteAsync(ct => SendAsync(actor, transfer, isNew: existing is null, to.Name, now, ct), cancellationToken);
        return new EditStockTransferResult(transfer.Id, transfer.Number);
    }

    /// <summary>In the transaction that writes it, so the stock can't change between the check and the save. The same goes for the steps below.</summary>
    private async Task SendAsync(Actor actor, StockTransfer transfer, bool isNew, string toName, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var work = await WorkAsync(actor, transfer, now, cancellationToken);
        var costs = new Dictionary<int, Money>();
        foreach (var line in transfer.Lines)
        {
            var balance = await BalanceAsync(work, line.ProductId, comesIn: false, cancellationToken);
            var cost = Rule(() =>
            {
                try
                {
                    return balance.IssueOut(line.QuantityInBase, allowNegative: false, now);
                }
                catch (DomainException ex)
                {
                    throw new DomainException($"{line.ProductName}: {ex.Message}");
                }
            });
            costs[line.LineNumber] = cost;
            var units = line.Serials.Select(GadgetSales.Split).ToList();
            await serials.EnsureCanLeaveAsync(actor.BranchId, line.ProductId, line.ProductName, units, null, cancellationToken);
            work.Units.AddRange(Units(line, line.Serials, SerialEntryType.TransferOut, transfer, toName));
            work.Movements.Add(Movement(work, balance, line, StockMovementType.TransferOut, -line.QuantityInBase, cost));
        }

        var userName = await UserNameAsync(actor, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, NumberPrefix, ct);
            transfer.MarkSent(number, costs, now, actor.UserId, userName, actor.ApprovedBy);
            if (isNew)
            {
                transfers.Add(transfer);
            }

            await StageAsync(work, number, ct);
            await outbox.EnqueueAsync(StockTransferEvents.Sent, "stock_transfer", transfer.Id, TransferSentPayload.From(transfer, work.Movements), ct);
            await AuditAsync(work, transfer, "stock.transfer_sent",
                new { number, to = toName, lines = transfer.Lines.Count, value = transfer.ValueSent.Amount, approvedBy = actor.ApprovedBy }, ct);
        }, cancellationToken);
    }

    public async Task DeleteDraftAsync(DeleteTransferDraftCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryTransfer, command.ApprovalId, cancellationToken);
        var transfer = await SentHereAsync(actor, command.TransferId, cancellationToken);
        if (!transfer.IsDraft)
        {
            throw new ValidationException("This transfer was sent. Cancel it instead.");
        }

        await unitOfWork.ExecuteAsync(_ =>
        {
            transfers.Remove(transfer);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>
    /// Calls the transfer off and puts the goods back into stock. The server is always asked first, because the other store may
    /// have received it. Without internet it works only while this device has never tried to upload the transfer.
    /// </summary>
    public async Task CancelAsync(CancelStockTransferCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryTransfer, command.ApprovalId, cancellationToken);
        var transfer = await SentHereAsync(actor, command.TransferId, cancellationToken);
        Rule(transfer.CheckCancel);
        if (transfer.FromDeviceId != actor.DeviceId)
        {
            throw new ValidationException("Cancel this transfer on the device that sent it, so the goods go back into its stock.");
        }

        var userName = await UserNameAsync(actor, cancellationToken);
        var entryId = ids.NewId();
        try
        {
            entryId = (await cloud.CancelAsync(transfer.Id, new CancelTransferRequest(entryId, clock.UtcNow, actor.UserId, userName), cancellationToken)).EntryId;
        }
        catch (CloudRequestException ex) when (ex.StatusCode == 404)
        {
            // The server has not received it (or is older than transfers), so no store can have received the goods.
        }
        catch (CloudRequestException ex)
        {
            if (ex.StatusCode is >= 400 and < 500 || await sentRecords.WasTriedAsync(StockTransferEvents.Sent, transfer.Id, cancellationToken))
            {
                throw new ValidationException(ex.StatusCode is >= 400 and < 500
                    ? ex.Message
                    : "Cancelling needs internet, because the other branch may already have received the goods. " + ex.Message, ex);
            }
        }

        var now = clock.UtcNow;
        var entry = Entry(entryId, StockTransferEntryType.Cancellation, actor, userName, now, []);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var work = await WorkAsync(actor, transfer, now, ct);
            foreach (var line in transfer.Lines)
            {
                await PutBackAsync(work, line, line.QuantityInBase, ct);
                work.Units.AddRange(Units(line, line.Serials, SerialEntryType.TransferBack, transfer, transfer.ToStoreName, "Transfer cancelled"));
            }

            await RecordAsync(work, transfer, entry, "stock.transfer_cancelled", ct);
        }, cancellationToken);
    }

    /// <summary>The receiving store counts goods into its stock at the cost they left with.</summary>
    public async Task ReceiveAsync(ReceiveStockTransferCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryReceive, command.ApprovalId, cancellationToken);
        await unitOfWork.ExecuteAsync(ct => ReceiveInsideAsync(actor, command, ct), cancellationToken);
    }

    private async Task ReceiveInsideAsync(Actor actor, ReceiveStockTransferCommand command, CancellationToken cancellationToken)
    {
        var transfer = await LoadAsync(actor, command.TransferId, cancellationToken);
        if (transfer.ToBranchId != actor.BranchId)
        {
            throw new ValidationException($"This transfer is for {transfer.ToStoreName}. Only that branch can receive it.");
        }

        var counted = WithSerials(transfer, command.Lines);
        Rule(() => transfer.CheckReceipt(counted, command.MoreComing));
        var now = clock.UtcNow;
        var userName = await UserNameAsync(actor, cancellationToken);
        var entry = Rule(() => new StockTransferEntry(ids.NewId(), StockTransferEntryType.Receipt, actor.BranchId, actor.DeviceId, actor.UserId, userName,
            actor.ApprovedBy, command.MoreComing, null, command.Note, now, counted));
        var work = await WorkAsync(actor, transfer, now, cancellationToken);
        foreach (var got in entry.Lines)
        {
            var line = transfer.Lines.Single(l => l.LineNumber == got.LineNumber);
            var product = await products.GetAsync(line.ProductId, cancellationToken);
            if (product is null || !product.HasUnit(line.UnitId))
            {
                throw new ValidationException($"{line.ProductName} is not on this device yet. Open Sync, tap Sync now, then receive again.");
            }

            var balance = await BalanceAsync(work, line.ProductId, comesIn: true, cancellationToken);
            Rule(() => balance.ReceiveIn(got.QuantityInBase, line.UnitCost, now));
            work.Movements.Add(Movement(work, balance, line, StockMovementType.TransferIn, got.QuantityInBase, line.UnitCost));
            await serials.EnsureNotHereAsync(actor.BranchId, line.ProductId, line.ProductName, got.Serials.Select(GadgetSales.Split), cancellationToken);
            work.Units.AddRange(Units(line, got.Serials, SerialEntryType.TransferIn, transfer, transfer.FromStoreName));
        }

        await RecordAsync(work, transfer, entry, "stock.transfer_received", cancellationToken);
    }

    /// <summary>The sending store's manager decides about goods the other store didn't get.</summary>
    public async Task SettleAsync(SettleStockTransferCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryTransfer, command.ApprovalId, cancellationToken);
        await unitOfWork.ExecuteAsync(ct => SettleInsideAsync(actor, command, ct), cancellationToken);
    }

    private async Task SettleInsideAsync(Actor actor, SettleStockTransferCommand command, CancellationToken cancellationToken)
    {
        var transfer = await SentHereAsync(actor, command.TransferId, cancellationToken);
        if (command.PutBack && transfer.FromDeviceId != actor.DeviceId)
        {
            throw new ValidationException("Put the goods back on the device that sent them, so they go back into its stock.");
        }

        var missing = WithSerials(transfer, command.Lines);
        Rule(() => transfer.CheckSettlement(missing));
        var now = clock.UtcNow;
        var userName = await UserNameAsync(actor, cancellationToken);
        var entry = Rule(() => new StockTransferEntry(ids.NewId(), command.PutBack ? StockTransferEntryType.PutBack : StockTransferEntryType.Loss,
            actor.BranchId, actor.DeviceId, actor.UserId, userName, actor.ApprovedBy, false, null, command.Note, now, missing));
        var work = await WorkAsync(actor, transfer, now, cancellationToken);
        foreach (var l in entry.Lines)
        {
            work.Units.AddRange(Units(transfer.Lines.Single(x => x.LineNumber == l.LineNumber), l.Serials,
                command.PutBack ? SerialEntryType.TransferBack : SerialEntryType.Removed, transfer, transfer.ToStoreName, command.PutBack ? null : "Lost in transfer"));
        }

        if (command.PutBack)
        {
            foreach (var back in entry.Lines)
            {
                await PutBackAsync(work, transfer.Lines.Single(l => l.LineNumber == back.LineNumber), back.QuantityInBase, cancellationToken);
            }
        }

        await RecordAsync(work, transfer, entry, command.PutBack ? "stock.transfer_put_back" : "stock.transfer_loss", cancellationToken);
    }

    /// <summary>Takes back one of two receipts of the same goods. Only for a flagged transfer, on the device that received it.</summary>
    public async Task ReverseReceiptAsync(ReverseTransferReceiptCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryTransfer, command.ApprovalId, cancellationToken);
        await unitOfWork.ExecuteAsync(ct => ReverseReceiptInsideAsync(actor, command, ct), cancellationToken);
    }

    private async Task ReverseReceiptInsideAsync(Actor actor, ReverseTransferReceiptCommand command, CancellationToken cancellationToken)
    {
        var transfer = await LoadAsync(actor, command.TransferId, cancellationToken);
        var receipt = Rule(() => transfer.CheckReceiptReversal(command.ReceiptId));
        if (receipt.DeviceId != actor.DeviceId || receipt.BranchId != actor.BranchId)
        {
            throw new ValidationException("Take this receipt back on the device that recorded it.");
        }

        var now = clock.UtcNow;
        var userName = await UserNameAsync(actor, cancellationToken);
        var entry = Rule(() => new StockTransferEntry(ids.NewId(), StockTransferEntryType.ReceiptReversal, actor.BranchId, actor.DeviceId, actor.UserId,
            userName, actor.ApprovedBy, false, receipt.Id, null, now, receipt.Lines.Select(l => new StockTransferEntryLine(l.LineNumber, l.QuantityInBase, l.Serials))));
        var work = await WorkAsync(actor, transfer, now, cancellationToken);
        foreach (var got in entry.Lines)
        {
            var line = transfer.Lines.Single(l => l.LineNumber == got.LineNumber);
            var balance = await BalanceAsync(work, line.ProductId, comesIn: false, cancellationToken);
            Rule(() =>
            {
                try
                {
                    balance.RemoveAtCost(got.QuantityInBase, line.UnitCost, now);
                }
                catch (DomainException ex)
                {
                    throw new DomainException($"{line.ProductName}: {ex.Message}");
                }
            });
            work.Movements.Add(Movement(work, balance, line, StockMovementType.TransferIn, -got.QuantityInBase, line.UnitCost));
            work.Units.AddRange(Units(line, transfer.SerialsOnlyIn(receipt, line.LineNumber), SerialEntryType.Removed, transfer, transfer.FromStoreName, "Receipt taken back"));
        }

        await RecordAsync(work, transfer, entry, "stock.transfer_receipt_reversed", cancellationToken);
    }

    private Task RecordAsync(StockWork work, StockTransfer transfer, StockTransferEntry entry, string action, CancellationToken cancellationToken)
    {
        Rule(() => transfer.Apply(entry, work.Now));
        return unitOfWork.ExecuteAsync(async ct =>
        {
            await StageAsync(work, transfer.Number, ct);
            await outbox.EnqueueAsync(StockTransferEvents.Entry, "stock_transfer", transfer.Id, TransferEntryPayload.From(transfer, entry, work.Movements), ct);
            await AuditAsync(work, transfer, action, new
            {
                number = transfer.Number,
                status = transfer.Status.ToString(),
                entry.MoreComing,
                entry.Note,
                lines = entry.Lines.Select(l => new { l.LineNumber, quantity = l.QuantityInBase.Value }),
                approvedBy = work.Actor.ApprovedBy,
            }, ct);
        }, cancellationToken);
    }

    private Task AuditAsync<T>(StockWork work, StockTransfer transfer, string action, T values, CancellationToken ct) =>
        auditLog.AppendAsync(new AuditEntry(action, "stock_transfer", transfer.Id, work.Actor.TenantId, work.Actor.BranchId, work.Actor.DeviceId,
            work.Actor.UserId, null, AuditJson.Of(values)), ct);

    private async Task StageAsync(StockWork work, string? number, CancellationToken ct)
    {
        work.NewBalances.ForEach(stock.Add);
        work.Movements.ForEach(stock.Add);
        await serials.RecordAsync(work.Actor, work.Now, work.Units.Select(u => u with { DocumentNumber = number }).ToList(), ct);
    }

    private static IEnumerable<SerialChange> Units(StockTransferLine line, IEnumerable<string> units, SerialEntryType type, StockTransfer transfer,
        string? otherStore, string? note = null) =>
        units.Select(s => new SerialChange(line.ProductId, line.Sku, line.ProductName, GadgetSales.Split(s), type, transfer.Id, Party: otherStore, Note: note));

    /// <summary>Which units an entry is about: all that are open, or the ones chosen, checked against the line.</summary>
    private static List<StockTransferEntryLine> WithSerials(StockTransfer transfer, IReadOnlyList<TransferQuantityInput>? inputs) =>
        (inputs ?? []).Select(i =>
        {
            var quantity = Rule(() => new Quantity(i.QuantityInBase));
            var line = transfer.Lines.FirstOrDefault(l => l.LineNumber == i.LineNumber);
            var open = line is null ? [] : transfer.SerialsOpen(line.LineNumber);
            if (line is null || open.Count == 0)
            {
                return Rule(() => new StockTransferEntryLine(i.LineNumber, quantity));
            }

            var given = (i.Serials ?? []).Select(s => Rule(() => UnitSerial.Normalize(s.Split(UnitSerial.Pair)[0]))).Distinct().ToList();
            var units = given.Count == 0 && quantity >= line.Open ? open
                : given.Select(s => open.FirstOrDefault(o => o.Split(UnitSerial.Pair).Contains(s))
                                    ?? throw new ValidationException($"{line.ProductName} {s} is not in this transfer or was already counted.")).Distinct().ToList();
            var without = Math.Max(0, line.Open.Value - open.Count);
            if (units.Count > quantity.Value || units.Count < quantity.Value - without)
            {
                throw new ValidationException($"{line.ProductName}: scan the serial number of each unit counted.");
            }

            return Rule(() => new StockTransferEntryLine(i.LineNumber, quantity, units));
        }).ToList();

    private async Task PutBackAsync(StockWork work, StockTransferLine line, Quantity quantity, CancellationToken ct)
    {
        var balance = await BalanceAsync(work, line.ProductId, comesIn: true, ct);
        Rule(() => balance.ReceiveIn(quantity, line.UnitCost, work.Now));
        work.Movements.Add(Movement(work, balance, line, StockMovementType.TransferBack, quantity, line.UnitCost));
    }

    private StockMovement Movement(StockWork work, StockBalance at, StockTransferLine line, StockMovementType type, Quantity delta, Money unitCost) =>
        new(ids.NewId(), work.Actor.TenantId, work.Actor.BranchId, work.Actor.DeviceId, work.Actor.UserId, line.ProductId, at.Area, type, delta, line.UnitId,
            line.InUnit(new Quantity(Math.Abs(delta.Value))), unitCost, work.TransferId, null, null, work.Now, work.Actor.ApprovedBy);

    /// <summary>A receiving branch where the service is off takes the goods into each item's own service.</summary>
    private async Task<StockWork> WorkAsync(Actor actor, StockTransfer transfer, DateTimeOffset now, CancellationToken ct)
    {
        var active = await areas.ActiveAsync(actor.TenantId, ct);
        return new StockWork(actor, transfer.Id, now, transfer.Area is { } a && (a & active) != 0 ? a : null, active);
    }

    private async Task<StockBalance> BalanceAsync(StockWork work, Guid productId, bool comesIn, CancellationToken ct)
    {
        if (work.Balances.TryGetValue(productId, out var cached))
        {
            return cached;
        }

        var place = comesIn
            ? await products.ReceivesAsync(outbox, auditLog, work.Actor, productId, work.Service, work.Active, work.Now, ct)
            : ServiceRules.Place(work.Service, (await products.GetAsync(productId, ct))?.Areas ?? BusinessArea.Store, work.Active);
        var balance = await stock.GetBalanceAsync(work.Actor.BranchId, productId, place, ct);
        if (balance is null)
        {
            balance = new StockBalance(ids.NewId(), work.Actor.TenantId, work.Actor.BranchId, productId, place, work.Now);
            work.NewBalances.Add(balance);
        }

        work.Balances[productId] = balance;
        return balance;
    }

    private async Task<List<StockTransferLine>> LinesAsync(Actor actor, IReadOnlyList<TransferLineInput>? inputs, CancellationToken ct)
    {
        var codes = (await units.ListAsync(actor.TenantId, ct)).ToDictionary(u => u.Id, u => u.Code);
        var lines = new List<StockTransferLine>();
        foreach (var input in inputs ?? [])
        {
            var product = await products.GetAsync(input.ProductId, ct);
            if (product is null || product.TenantId != actor.TenantId)
            {
                throw new ValidationException("Product not found.");
            }

            if (product.Type != ProductType.Stock)
            {
                throw new ValidationException($"{product.Name} is not a stock item, so it can't be transferred.");
            }

            var serialized = product.SerialTracking == SerialTracking.None ? []
                : await serials.ReadAsync(actor.BranchId, product.Id, product.Name, product.SerialTracking, input.Serials, ct);
            lines.Add(Rule(() =>
            {
                var size = product.QuantityInBase(input.UnitId);
                var quantity = new Quantity(new Quantity(input.Quantity).Value * size.Value);
                SerialLedger.CheckCount(product.Name, serialized.Count, quantity.Value, exact: false);
                return new StockTransferLine(product.Id, product.Sku, product.Name, input.UnitId, codes.GetValueOrDefault(input.UnitId, "?"), size,
                    codes.GetValueOrDefault(product.BaseUnitId, "?"), quantity, Money.Zero, serialized.Select(s => s.Text).ToList());
            }));
        }

        return lines;
    }

    private static StockTransferEntry Entry(Guid id, StockTransferEntryType type, Actor actor, string? userName, DateTimeOffset now,
        IEnumerable<StockTransferEntryLine> lines) =>
        new(id, type, actor.BranchId, actor.DeviceId, actor.UserId, userName, actor.ApprovedBy, false, null, null, now, lines);

    private async Task<string?> UserNameAsync(Actor actor, CancellationToken ct) => (await users.GetAsync(actor.UserId, ct))?.DisplayName;

    /// <summary>Of this business, and sent or received by this store.</summary>
    private async Task<StockTransfer> LoadAsync(Actor actor, Guid id, CancellationToken ct)
    {
        var transfer = await transfers.GetAsync(id, ct);
        return transfer is not null && transfer.TenantId == actor.TenantId
               && (transfer.FromBranchId == actor.BranchId || transfer.ToBranchId == actor.BranchId)
            ? transfer
            : throw new ValidationException("Transfer not found.");
    }

    private async Task<StockTransfer> SentHereAsync(Actor actor, Guid id, CancellationToken ct)
    {
        var transfer = await LoadAsync(actor, id, ct);
        return transfer.FromBranchId == actor.BranchId
            ? transfer
            : throw new ValidationException(string.Create(CultureInfo.InvariantCulture, $"Only {transfer.FromStoreName}, the sending branch, can do this."));
    }

    private static T Rule<T>(Func<T> change)
    {
        try
        {
            return change();
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }
    }

    private static void Rule(Action change) => Rule(() =>
    {
        change();
        return true;
    });

    /// <summary>The stock changes of one step, staged together.</summary>
    private sealed class StockWork(Actor actor, Guid transferId, DateTimeOffset now, BusinessArea? service, BusinessArea active)
    {
        public BusinessArea? Service { get; } = service;

        public BusinessArea Active { get; } = active;

        public Actor Actor { get; } = actor;

        public Guid TransferId { get; } = transferId;

        public DateTimeOffset Now { get; } = now;

        public Dictionary<Guid, StockBalance> Balances { get; } = [];

        public List<StockBalance> NewBalances { get; } = [];

        public List<StockMovement> Movements { get; } = [];

        /// <summary>What happens to the units with serial numbers.</summary>
        public List<SerialChange> Units { get; } = [];
    }
}
