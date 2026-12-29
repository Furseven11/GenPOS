using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Inventory;

public static class InventoryEvents
{
    public const string DocumentPosted = "inventory.document.posted";
    public const string ReorderLevelSet = "inventory.reorder_level.set";
}

/// <param name="UnitCost">Cost of one <paramref name="UnitId"/> (deliveries and opening stock); ignored otherwise.</param>
/// <param name="Serials">Serial numbers of the units (Sprint 14). There may be fewer than units: the rest can be added later.</param>
public sealed record StockLineInput(Guid ProductId, Guid UnitId, decimal Quantity, decimal? UnitCost = null,
    StockLineDirection Direction = StockLineDirection.In, IReadOnlyList<string>? Serials = null);

public sealed record CreateStockDocumentCommand(StockDocumentType Type, Guid? ApprovalId = null);

/// <param name="SupplierId">Deliveries: the supplier picked from the list (its name replaces <paramref name="Supplier"/>).</param>
public sealed record SaveStockDocumentCommand(
    Guid DocumentId,
    string? Supplier,
    string? Reference,
    AdjustmentReason? Reason,
    string? Notes,
    IReadOnlyList<StockLineInput> Lines,
    Guid? ApprovalId = null,
    Guid? SupplierId = null,
    Guid? PurchaseOrderId = null);

/// <summary>
/// The document screen's save: creates the draft when <paramref name="DocumentId"/> is null, replaces its header and lines, and
/// posts it when <paramref name="Post"/> is set. One permission check (and one manager approval) covers the whole step.
/// </summary>
public sealed record EditStockDocumentCommand(
    Guid? DocumentId,
    StockDocumentType Type,
    string? Supplier,
    string? Reference,
    AdjustmentReason? Reason,
    string? Notes,
    IReadOnlyList<StockLineInput> Lines,
    bool Post,
    Guid? ApprovalId = null,
    Guid? SupplierId = null,
    Guid? PurchaseOrderId = null,
    Purchasing.SupplierPaymentInput? Payment = null,
    PaperWidth Width = PaperWidth.Mm80);

/// <param name="Number">Set when the document was posted.</param>
/// <param name="CashSlip">The cash-out slip when a listed supplier's delivery was paid from the drawer.</param>
public sealed record EditStockDocumentResult(Guid DocumentId, string? Number, ReceiptDocument? CashSlip = null);

/// <param name="Payment">Deliveries from a listed supplier: paid now (null = on the supplier's terms).</param>
public sealed record PostStockDocumentCommand(Guid DocumentId, Guid? ApprovalId = null, Purchasing.SupplierPaymentInput? Payment = null,
    PaperWidth Width = PaperWidth.Mm80);

/// <summary>"Add stock" on the product screen: one item that came in, posted as a delivery without a supplier (docs/SPRINT-25.md).</summary>
/// <param name="UnitCost">Cost of one <paramref name="UnitId"/>; null keeps the item's present average cost.</param>
public sealed record AddStockCommand(Guid ProductId, Guid UnitId, decimal Quantity, decimal? UnitCost = null, IReadOnlyList<string>? Serials = null,
    Guid? ApprovalId = null);

public sealed record DeleteStockDraftCommand(Guid DocumentId, Guid? ApprovalId = null);

public sealed record ReverseStockDocumentCommand(Guid DocumentId, Guid? ApprovalId = null);

/// <param name="Area">Count only the items this business lists; null = everything.</param>
public sealed record StartCountCommand(Guid? CategoryId, bool Blind, Guid? ApprovalId = null, BusinessArea? Area = null);

/// <param name="Counted">Counted quantity in the product's base unit; null clears the line.</param>
public sealed record SetCountedCommand(Guid DocumentId, Guid ProductId, decimal? Counted, Guid? ApprovalId = null);

/// <summary>Open a sack / repack in one step: e.g. 1 SACK of the sack item → 25 KG of the loose item.</summary>
public sealed record ConvertStockCommand(
    Guid FromProductId,
    Guid FromUnitId,
    decimal FromQuantity,
    Guid ToProductId,
    Guid ToUnitId,
    decimal ToQuantity,
    string? Notes = null,
    Guid? ApprovalId = null);

public sealed record SetReorderLevelCommand(Guid ProductId, decimal Level, Guid? ApprovalId = null);

/// <summary>
/// Stock documents: opening stock, deliveries, adjustments, open sack / repack and counts, and their reversals.
/// Posting writes the movements, the balances, the outbox event and the audit entry in one unit of work.
/// </summary>
public sealed class InventoryHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    Purchasing.PurchasingPoster purchasing,
    ISupplierRepository suppliers,
    IStockRepository stock,
    IStockDocumentRepository documents,
    IProductRepository products,
    ICategoryRepository categories,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock,
    Gadgets.SerialLedger serials,
    Catalog.BusinessAreas areas)
{
    /// <summary>Permission needed to create, edit and post each document type (counts post with inventory.adjust).</summary>
    public static string EditPermission(StockDocumentType type) => type switch
    {
        StockDocumentType.Opening or StockDocumentType.Delivery => Permissions.InventoryReceive,
        StockDocumentType.Count => Permissions.InventoryCount,
        _ => Permissions.InventoryAdjust,
    };

    public static string PostPermission(StockDocumentType type) =>
        type == StockDocumentType.Count ? Permissions.InventoryAdjust : EditPermission(type);

    public async Task<Guid> CreateDraftAsync(CreateStockDocumentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Type == StockDocumentType.Count)
        {
            throw new ValidationException("Start a count with StartCountAsync.");
        }

        var actor = await authorization.EnsureAsync(EditPermission(command.Type), command.ApprovalId, cancellationToken);
        var doc = Rule(() => new StockDocument(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, command.Type, clock.UtcNow,
            actor.UserId));
        await unitOfWork.ExecuteAsync(_ =>
        {
            documents.Add(doc);
            return Task.CompletedTask;
        }, cancellationToken);
        return doc.Id;
    }

    public async Task SaveDraftAsync(SaveStockDocumentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var doc = await LoadAsync(command.DocumentId, cancellationToken);
        var actor = await authorization.EnsureAsync(EditPermission(doc.Type), command.ApprovalId, cancellationToken);
        CheckStore(actor, doc);
        if (doc.Type == StockDocumentType.Count)
        {
            throw new ValidationException("Enter counted quantities line by line.");
        }

        var now = clock.UtcNow;
        var lines = await BuildLinesAsync(actor, doc.Type, command.Lines, cancellationToken);
        var supplierName = await SupplierNameAsync(actor, command.SupplierId, command.Supplier, cancellationToken);
        Rule(() =>
        {
            doc.SetHeader(supplierName, command.Reference, command.Reason, command.Notes, now);
            doc.SetSupplier(command.SupplierId, command.PurchaseOrderId, now);
            doc.ReplaceLines(lines, now);
        });
        await unitOfWork.ExecuteAsync(_ => Task.CompletedTask, cancellationToken);
    }

    public async Task<EditStockDocumentResult> SaveAsync(EditStockDocumentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Type == StockDocumentType.Count)
        {
            throw new ValidationException("Enter counted quantities line by line.");
        }

        var existing = command.DocumentId is { } id ? await LoadAsync(id, cancellationToken) : null;
        if (existing is not null && existing.Type != command.Type)
        {
            throw new ValidationException("The document type can't be changed.");
        }

        var payment = command.Post ? command.Payment : null;
        var actor = await EnsureWithPaymentAsync(EditPermission(command.Type), payment, command.ApprovalId, cancellationToken);
        var now = clock.UtcNow;
        var doc = existing ?? Rule(() => new StockDocument(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, command.Type, now,
            actor.UserId));
        CheckStore(actor, doc);
        var lines = await BuildLinesAsync(actor, doc.Type, command.Lines, cancellationToken);
        var supplierName = await SupplierNameAsync(actor, command.SupplierId, command.Supplier, cancellationToken);
        Rule(() =>
        {
            doc.SetHeader(supplierName, command.Reference, command.Reason, command.Notes, now);
            doc.SetSupplier(command.SupplierId, command.PurchaseOrderId, now);
            doc.ReplaceLines(lines, now);
        });

        if (command.Post)
        {
            Rule(doc.Validate);
            var plan = await purchasing.PrepareAsync(actor, doc, payment, cancellationToken);
            var slip = await PostCoreAsync(actor, doc, cancellationToken, isNew: existing is null, plan, command.Width);
            return new EditStockDocumentResult(doc.Id, doc.Number, slip);
        }

        await unitOfWork.ExecuteAsync(_ =>
        {
            if (existing is null)
            {
                documents.Add(doc);
            }

            return Task.CompletedTask;
        }, cancellationToken);
        return new EditStockDocumentResult(doc.Id, null);
    }

    /// <summary>
    /// Adds stock of one item in one step. It is an ordinary posted delivery, so it has a number, moves the average cost, reaches the other
    /// counters and can be reversed like any other. Needs inventory.receive (checked by <see cref="SaveAsync"/>).
    /// </summary>
    public async Task<EditStockDocumentResult> AddStockAsync(AddStockCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var cost = command.UnitCost;
        if (cost is null)
        {
            var actor = authorization.RequireSignedIn();
            var product = await StockProductAsync(actor, command.ProductId, cancellationToken);
            var balance = (await stock.ListBalancesAsync(actor.BranchId, [product.Id], cancellationToken)).FirstOrDefault();
            if (balance is null || balance.AverageCost.Amount <= 0)
            {
                throw new ValidationException($"Type what one costs you. {product.Name} has no cost yet.");
            }

            cost = Rule(() => decimal.Round(balance.AverageCost.Amount * product.QuantityInBase(command.UnitId).Value, 4));
        }

        return await SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, null, null, null, null,
            [new StockLineInput(command.ProductId, command.UnitId, command.Quantity, cost, Serials: command.Serials)], Post: true, command.ApprovalId), cancellationToken);
    }

    private async Task<List<StockDocumentLine>> BuildLinesAsync(Actor actor, StockDocumentType type, IReadOnlyList<StockLineInput>? inputs,
        CancellationToken ct)
    {
        var lines = new List<StockDocumentLine>();
        foreach (var input in inputs ?? [])
        {
            var product = await StockProductAsync(actor, input.ProductId, ct);
            var units = product.SerialTracking == Domain.Gadgets.SerialTracking.None ? []
                : await serials.ReadAsync(actor.BranchId, product.Id, product.Name, product.SerialTracking, input.Serials, ct);
            lines.Add(Rule(() =>
            {
                var qty = new Quantity(input.Quantity);
                if (qty <= Quantity.Zero)
                {
                    throw new DomainException($"{product.Name}: the quantity must be more than zero.");
                }

                var perUnit = product.QuantityInBase(input.UnitId);
                var receiving = type is StockDocumentType.Delivery or StockDocumentType.Opening;
                var cost = receiving ? new Money(input.UnitCost ?? 0m) : Money.Zero;
                var direction = receiving ? StockLineDirection.In : input.Direction;
                Gadgets.SerialLedger.CheckCount(product.Name, units.Count, qty.Value * perUnit.Value, exact: false);
                return new StockDocumentLine(product.Id, input.UnitId, qty, new Quantity(qty.Value * perUnit.Value), cost, direction,
                    serials: units.Select(u => u.Text).ToList());
            }));
        }

        return lines;
    }

    public async Task DeleteDraftAsync(DeleteStockDraftCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var doc = await LoadAsync(command.DocumentId, cancellationToken);
        var actor = await authorization.EnsureAsync(EditPermission(doc.Type), command.ApprovalId, cancellationToken);
        CheckStore(actor, doc);
        if (!doc.IsDraft)
        {
            throw new ValidationException("A posted document can't be deleted. Reverse it instead.");
        }

        await unitOfWork.ExecuteAsync(_ =>
        {
            documents.Remove(doc);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>Posts a draft: writes its stock movements. Returns the document number.</summary>
    public async Task<string> PostAsync(PostStockDocumentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var doc = await LoadAsync(command.DocumentId, cancellationToken);
        var actor = await EnsureWithPaymentAsync(PostPermission(doc.Type), command.Payment, command.ApprovalId, cancellationToken);
        CheckStore(actor, doc);
        Rule(doc.Validate);
        var plan = await purchasing.PrepareAsync(actor, doc, command.Payment, cancellationToken);
        await PostCoreAsync(actor, doc, cancellationToken, plan: plan, width: command.Width);
        return doc.Number!;
    }

    public async Task<Guid> StartCountAsync(StartCountCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryCount, command.ApprovalId, cancellationToken);
        var now = clock.UtcNow;
        var categoryIds = command.CategoryId is { } c ? await WithDescendantsAsync(actor.TenantId, c, cancellationToken) : null;
        var area = await areas.FilterAsync(actor.TenantId, command.Area, cancellationToken);
        var toCount = (await stock.ListStockItemsAsync(actor.TenantId, null, cancellationToken))
            .Where(p => area is null || area.Includes(p.Areas))
            .Where(p => categoryIds is null || categoryIds.Contains(p.CategoryId ?? CategoryTree.NoCategory))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (toCount.Count == 0)
        {
            throw new ValidationException("There are no stock items to count here.");
        }

        var balances = (await stock.ListBalancesAsync(actor.BranchId, null, cancellationToken)).ToDictionary(b => b.ProductId);
        var doc = Rule(() =>
        {
            var d = new StockDocument(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, StockDocumentType.Count, now, actor.UserId);
            d.SetCountScope(command.CategoryId, command.Blind, now);
            d.ReplaceLines(toCount.Select(p => new StockDocumentLine(p.ProductId, p.BaseUnitId, Quantity.Zero, Quantity.Zero, Money.Zero,
                StockLineDirection.In, balances.TryGetValue(p.ProductId, out var b) ? b.OnHand : Quantity.Zero)), now);
            return d;
        });
        await unitOfWork.ExecuteAsync(_ =>
        {
            documents.Add(doc);
            return Task.CompletedTask;
        }, cancellationToken);
        return doc.Id;
    }

    public async Task SetCountedAsync(SetCountedCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var doc = await LoadAsync(command.DocumentId, cancellationToken);
        var actor = await authorization.EnsureAsync(Permissions.InventoryCount, command.ApprovalId, cancellationToken);
        CheckStore(actor, doc);
        var product = await products.GetAsync(command.ProductId, cancellationToken) ?? throw new ValidationException("Product not found.");
        Rule(() => doc.SetCounted(product.Id, command.Counted is { } c ? new Quantity(c) : null, clock.UtcNow));
        await unitOfWork.ExecuteAsync(_ => Task.CompletedTask, cancellationToken);
    }

    /// <summary>Open sack / repack in one step (creates and posts a conversion document). Returns the document number.</summary>
    public async Task<string> ConvertAsync(ConvertStockCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryAdjust, command.ApprovalId, cancellationToken);
        var from = await StockProductAsync(actor, command.FromProductId, cancellationToken);
        var to = await StockProductAsync(actor, command.ToProductId, cancellationToken);
        var now = clock.UtcNow;
        var doc = Rule(() =>
        {
            var d = new StockDocument(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, StockDocumentType.Conversion, now,
                actor.UserId);
            d.SetHeader(null, null, null, command.Notes, now);
            var fromQty = new Quantity(command.FromQuantity);
            var toQty = new Quantity(command.ToQuantity);
            d.ReplaceLines(
            [
                new StockDocumentLine(from.Id, command.FromUnitId, fromQty, new Quantity(fromQty.Value * from.QuantityInBase(command.FromUnitId).Value),
                    Money.Zero, StockLineDirection.Out),
                new StockDocumentLine(to.Id, command.ToUnitId, toQty, new Quantity(toQty.Value * to.QuantityInBase(command.ToUnitId).Value),
                    Money.Zero, StockLineDirection.In),
            ], now);
            d.Validate();
            return d;
        });
        await PostCoreAsync(actor, doc, cancellationToken, isNew: true);
        return doc.Number!;
    }

    /// <summary>Cancels a posted document with a reversal document of opposite movements. Returns the reversal's number.</summary>
    public async Task<string> ReverseAsync(ReverseStockDocumentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var original = await LoadAsync(command.DocumentId, cancellationToken);
        var actor = await authorization.EnsureAsync(Permissions.InventoryAdjust, command.ApprovalId, cancellationToken);
        CheckStore(actor, original);
        string number = null!;
        await unitOfWork.ExecuteAsync(async ct => number = await ReverseInsideAsync(actor, original, ct), cancellationToken);
        return number;
    }

    private async Task<string> ReverseInsideAsync(Actor actor, StockDocument original, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        Rule(() => original.MarkReversed(now));

        var movements = await stock.ListMovementsByDocumentAsync(original.Id, cancellationToken);
        var lots = await stock.ListCostLotsByDocumentAsync(original.Id, cancellationToken);
        var reversal = Rule(() =>
        {
            var d = new StockDocument(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, original.Type, now, actor.UserId);
            d.MarkAsReversalOf(original);
            d.ReplaceLines(original.Lines.Select(l => new StockDocumentLine(l.ProductId, l.UnitId, l.Quantity, l.QuantityInBase, l.UnitCost,
                l.Direction == StockLineDirection.In ? StockLineDirection.Out : StockLineDirection.In, serials: l.Serials)), now);
            return d;
        });

        var balances = new Dictionary<Guid, StockBalance>();
        var newMovements = new List<StockMovement>();
        var newBalances = new List<StockBalance>();

        // Take back what came in first, so a reversal fails cleanly when that stock was already used.
        foreach (var m in movements.OrderBy(m => m.QuantityDelta.Value > 0 ? 0 : 1))
        {
            var balance = await BalanceAsync(actor, m.ProductId, balances, newBalances, now, cancellationToken);
            var qty = new Quantity(Math.Abs(m.QuantityDelta.Value));
            Rule(() =>
            {
                if (m.QuantityDelta > Quantity.Zero)
                {
                    balance.RemoveAtCost(qty, m.UnitCost, now);
                }
                else
                {
                    balance.ReceiveIn(qty, m.UnitCost, now);
                }
            });
            newMovements.Add(new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, m.ProductId, m.Type,
                -m.QuantityDelta, m.UnitId, m.QuantityEntered, m.UnitCost, reversal.Id, m.Reason, m.Id, now, actor.ApprovedBy));
        }

        foreach (var lot in lots)
        {
            lot.MarkReversed();
        }

        var units = await SerialsAsync(actor, original, reversing: true, cancellationToken);

        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, Prefix(original.Type), ct);
            reversal.MarkPosted(number, now, actor.UserId, actor.ApprovedBy);
            documents.Add(reversal);
            await purchasing.ReverseAsync(actor, original, reversal, ct);
            newBalances.ForEach(stock.Add);
            newMovements.ForEach(stock.Add);
            await serials.RecordAsync(actor, now, units.Select(u => u with { DocumentId = reversal.Id, DocumentNumber = number }).ToList(), ct);
            await outbox.EnqueueAsync(InventoryEvents.DocumentPosted, "stock_document", reversal.Id, Payload(reversal, newMovements), ct);
            await auditLog.AppendAsync(new AuditEntry("stock.document_reversed", "stock_document", original.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null,
                AuditJson.Of(new { original = original.Number, reversal = number, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return reversal.Number!;
    }

    public async Task SetReorderLevelAsync(SetReorderLevelCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InventoryAdjust, command.ApprovalId, cancellationToken);
        var product = await StockProductAsync(actor, command.ProductId, cancellationToken);
        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var created = new List<StockBalance>();
            var balance = await BalanceAsync(actor, product.Id, [], created, now, ct);
            var old = balance.ReorderLevel.Value;
            Rule(() => balance.SetReorderLevel(new Quantity(command.Level), now));
            created.ForEach(stock.Add);
            await outbox.EnqueueAsync(InventoryEvents.ReorderLevelSet, "stock_balance", balance.Id,
                new { balance.Id, balance.TenantId, balance.BranchId, balance.ProductId, ReorderLevel = balance.ReorderLevel.Value, balance.RowVersion },
                ct);
            await auditLog.AppendAsync(new AuditEntry("stock.reorder_level_set", "product", product.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, AuditJson.Of(new { reorderLevel = old }),
                AuditJson.Of(new { reorderLevel = balance.ReorderLevel.Value, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    /// <summary>Reads the stock and writes in one transaction, so a download or a sale in between can't change what was read.</summary>
    private async Task<ReceiptDocument?> PostCoreAsync(Actor actor, StockDocument doc, CancellationToken cancellationToken, bool isNew = false,
        Purchasing.DeliveryPlan? plan = null, PaperWidth width = PaperWidth.Mm80)
    {
        ReceiptDocument? slip = null;
        await unitOfWork.ExecuteAsync(async ct => slip = await PostInsideAsync(actor, doc, isNew, plan, width, ct), cancellationToken);
        return slip;
    }

    private async Task<ReceiptDocument?> PostInsideAsync(Actor actor, StockDocument doc, bool isNew, Purchasing.DeliveryPlan? plan, PaperWidth width,
        CancellationToken cancellationToken)
    {
        ReceiptDocument? slip = null;
        var now = clock.UtcNow;
        var balances = new Dictionary<Guid, StockBalance>();
        var newBalances = new List<StockBalance>();
        var movements = new List<StockMovement>();
        var lots = new List<CostLot>();

        StockMovement Move(StockDocumentLine line, StockMovementType type, Quantity delta, Money unitCost, AdjustmentReason? reason = null) =>
            new(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, line.ProductId, type, delta, line.UnitId,
                line.Quantity, unitCost, doc.Id, reason, null, now, actor.ApprovedBy);

        switch (doc.Type)
        {
            case StockDocumentType.Opening:
            case StockDocumentType.Delivery:
                foreach (var line in doc.Lines)
                {
                    var balance = await BalanceAsync(actor, line.ProductId, balances, newBalances, now, cancellationToken);
                    if (doc.Type == StockDocumentType.Opening && balance.MovementCount > 0)
                    {
                        var name = (await products.GetAsync(line.ProductId, cancellationToken))?.Name ?? "A product";
                        throw new ValidationException($"{name} already has stock movements. Use an adjustment instead of opening stock.");
                    }

                    var cost = line.UnitCostPerBase;
                    Rule(() => balance.ReceiveIn(line.QuantityInBase, cost, now));
                    var move = Move(line, doc.Type == StockDocumentType.Opening ? StockMovementType.Opening : StockMovementType.Receipt,
                        line.QuantityInBase, cost);
                    movements.Add(move);
                    lots.Add(new CostLot(ids.NewId(), actor.TenantId, actor.BranchId, line.ProductId, doc.Id, move.Id, line.QuantityInBase, cost,
                        doc.Supplier, now));
                }

                break;

            case StockDocumentType.Adjustment:
                foreach (var line in doc.Lines)
                {
                    var balance = await BalanceAsync(actor, line.ProductId, balances, newBalances, now, cancellationToken);
                    if (line.Direction == StockLineDirection.In)
                    {
                        var cost = balance.AverageCost;
                        Rule(() => balance.ReceiveIn(line.QuantityInBase, cost, now));
                        movements.Add(Move(line, StockMovementType.AdjustmentIn, line.QuantityInBase, cost, doc.Reason));
                    }
                    else
                    {
                        var cost = await IssueAsync(balance, line, now, cancellationToken);
                        movements.Add(Move(line, StockMovementType.AdjustmentOut, -line.QuantityInBase, cost, doc.Reason));
                    }
                }

                break;

            case StockDocumentType.Conversion:
            {
                var outLine = doc.Lines.Single(l => l.Direction == StockLineDirection.Out);
                var inLine = doc.Lines.Single(l => l.Direction == StockLineDirection.In);
                var fromBalance = await BalanceAsync(actor, outLine.ProductId, balances, newBalances, now, cancellationToken);
                var outCost = await IssueAsync(fromBalance, outLine, now, cancellationToken);
                movements.Add(Move(outLine, StockMovementType.ConversionOut, -outLine.QuantityInBase, outCost));

                // The cost moves with the stock: what left the sack is what the loose stock is worth.
                var total = outCost.Amount * outLine.QuantityInBase.Value;
                var inCost = new Money(total / inLine.QuantityInBase.Value);
                var toBalance = await BalanceAsync(actor, inLine.ProductId, balances, newBalances, now, cancellationToken);
                Rule(() => toBalance.ReceiveIn(inLine.QuantityInBase, inCost, now));
                movements.Add(Move(inLine, StockMovementType.ConversionIn, inLine.QuantityInBase, inCost));
                break;
            }

            case StockDocumentType.Count:
                foreach (var line in doc.Lines.Where(l => l.Counted is not null))
                {
                    var delta = line.Counted!.Value.Value - (line.Expected ?? Quantity.Zero).Value;
                    if (delta == 0)
                    {
                        continue;
                    }

                    var balance = await BalanceAsync(actor, line.ProductId, balances, newBalances, now, cancellationToken);
                    var qty = new Quantity(Math.Abs(delta));
                    if (delta > 0)
                    {
                        var cost = balance.AverageCost;
                        Rule(() => balance.ReceiveIn(qty, cost, now));
                        movements.Add(new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, line.ProductId,
                            StockMovementType.CountVariance, qty, line.UnitId, qty, cost, doc.Id, null, null, now, actor.ApprovedBy));
                    }
                    else
                    {
                        var name = (await products.GetAsync(line.ProductId, cancellationToken))?.Name ?? "A product";
                        var cost = Rule(() =>
                        {
                            try
                            {
                                return balance.IssueOut(qty, allowNegative: false, now);
                            }
                            catch (DomainException ex)
                            {
                                throw new DomainException($"{name}: stock changed since the count started. {ex.Message} Start a new count.");
                            }
                        });
                        movements.Add(new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, line.ProductId,
                            StockMovementType.CountVariance, -qty, line.UnitId, qty, cost, doc.Id, null, null, now, actor.ApprovedBy));
                    }
                }

                break;
        }

        var units = await SerialsAsync(actor, doc, reversing: false, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, Prefix(doc.Type), ct);
            doc.MarkPosted(number, now, actor.UserId, actor.ApprovedBy);
            if (isNew)
            {
                documents.Add(doc);
            }

            newBalances.ForEach(stock.Add);
            movements.ForEach(stock.Add);
            lots.ForEach(stock.Add);
            await serials.RecordAsync(actor, now, units.Select(u => u with { DocumentId = doc.Id, DocumentNumber = number }).ToList(), ct);
            if (plan is not null)
            {
                slip = await purchasing.WriteAsync(actor, doc, plan, width, ct);
            }

            await outbox.EnqueueAsync(InventoryEvents.DocumentPosted, "stock_document", doc.Id, Payload(doc, movements), ct);
            await auditLog.AppendAsync(new AuditEntry($"stock.{doc.Type.ToString().ToLowerInvariant()}_posted", "stock_document", doc.Id,
                actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(new
                {
                    number,
                    doc.Supplier,
                    doc.Reference,
                    Reason = doc.Reason?.ToString(),
                    Lines = movements.Count,
                    Value = movements.Sum(m => m.CostAmount.Amount),
                    approvedBy = actor.ApprovedBy,
                })), ct);
        }, cancellationToken);
        return slip;
    }

    /// <summary>What posting (or reversing) this document does to its serial numbers, checked before anything is written.</summary>
    private async Task<List<Gadgets.SerialChange>> SerialsAsync(Actor actor, StockDocument doc, bool reversing, CancellationToken ct)
    {
        var changes = new List<Gadgets.SerialChange>();
        var seen = new HashSet<(Guid, string)>();
        foreach (var line in doc.Lines.Where(l => l.Serials.Count > 0))
        {
            var product = await products.GetAsync(line.ProductId, ct) ?? throw new ValidationException("Product not found.");
            var units = line.Serials.Select(Gadgets.GadgetSales.Split).ToList();
            if (units.FirstOrDefault(u => !seen.Add((product.Id, u.First))) is { } twice)
            {
                throw new ValidationException($"{product.Name}: {twice.Display} is on two lines.");
            }

            var comesIn = (line.Direction == StockLineDirection.In) != reversing;
            if (comesIn)
            {
                await serials.EnsureNotHereAsync(actor.BranchId, product.Id, product.Name, units, ct);
            }
            else
            {
                await serials.EnsureCanLeaveAsync(actor.BranchId, product.Id, product.Name, units, null, ct);
            }

            var type = !comesIn ? Domain.Gadgets.SerialEntryType.Removed
                : reversing ? Domain.Gadgets.SerialEntryType.BackInStock
                : doc.Type == StockDocumentType.Delivery ? Domain.Gadgets.SerialEntryType.Received
                : Domain.Gadgets.SerialEntryType.Registered;
            var note = reversing ? "Document reversed" : doc.Reason is { } reason ? ReasonText(reason) : null;
            changes.AddRange(units.Select(u => new Gadgets.SerialChange(product.Id, product.Sku, product.Name, u, type, Party: comesIn ? doc.Supplier : null,
                Note: note)));
        }

        return changes;
    }

    /// <summary>The delivery's supplier text: the listed supplier's name when one was picked.</summary>
    private async Task<string?> SupplierNameAsync(Actor actor, Guid? supplierId, string? typed, CancellationToken ct)
    {
        if (supplierId is not { } id)
        {
            return typed;
        }

        var supplier = await suppliers.GetAsync(id, ct);
        if (supplier is null || supplier.TenantId != actor.TenantId)
        {
            throw new ValidationException("Supplier not found.");
        }

        return supplier.Name;
    }

    /// <summary>One approval covers receiving and, when the delivery is paid now, paying the supplier (and the drawer cash out).</summary>
    private Task<Actor> EnsureWithPaymentAsync(string permission, Purchasing.SupplierPaymentInput? payment, Guid? approvalId, CancellationToken ct)
    {
        var extra = Purchasing.PurchasingPoster.ExtraPermissions(payment);
        return extra.Count == 0
            ? authorization.EnsureAsync(permission, approvalId, ct)
            : ApprovalRules.EnsureAllAsync(authorization, permissionResolver, [.. extra, permission], approvalId, ct);
    }

    private async Task<Money> IssueAsync(StockBalance balance, StockDocumentLine line, DateTimeOffset now, CancellationToken ct)
    {
        var name = (await products.GetAsync(line.ProductId, ct))?.Name ?? "A product";
        return Rule(() =>
        {
            try
            {
                return balance.IssueOut(line.QuantityInBase, allowNegative: false, now);
            }
            catch (DomainException ex)
            {
                throw new DomainException($"{name}: {ex.Message}");
            }
        });
    }

    private async Task<StockBalance> BalanceAsync(Actor actor, Guid productId, Dictionary<Guid, StockBalance> cache, List<StockBalance> created,
        DateTimeOffset now, CancellationToken ct)
    {
        if (cache.TryGetValue(productId, out var cached))
        {
            return cached;
        }

        var balance = await stock.GetBalanceAsync(actor.BranchId, productId, ct);
        if (balance is null)
        {
            balance = new StockBalance(ids.NewId(), actor.TenantId, actor.BranchId, productId, now);
            created.Add(balance);
        }

        cache[productId] = balance;
        return balance;
    }

    /// <summary>Posts a document built elsewhere in the Application layer (CSV opening stock); joins an outer unit of work.</summary>
    internal Task PostNewAsync(Actor actor, StockDocument doc, CancellationToken ct)
    {
        Rule(doc.Validate);
        return PostCoreAsync(actor, doc, ct, isNew: true);
    }

    private async Task<Product> StockProductAsync(Actor actor, Guid productId, CancellationToken ct)
    {
        var product = await products.GetAsync(productId, ct);
        if (product is null || product.TenantId != actor.TenantId)
        {
            throw new ValidationException("Product not found.");
        }

        if (product.Type != ProductType.Stock)
        {
            throw new ValidationException($"{product.Name} is not a stock item, so it has no stock.");
        }

        return product;
    }

    private async Task<StockDocument> LoadAsync(Guid id, CancellationToken ct) =>
        await documents.GetAsync(id, ct) ?? throw new ValidationException("Document not found.");

    private static void CheckStore(Actor actor, StockDocument doc)
    {
        if (doc.TenantId != actor.TenantId || doc.BranchId != actor.BranchId)
        {
            throw new ValidationException("Document not found.");
        }
    }

    private async Task<HashSet<Guid>> WithDescendantsAsync(Guid tenantId, Guid categoryId, CancellationToken ct) =>
        CategoryTree.WithDescendants(await categories.ListAsync(tenantId, ct), categoryId);

    internal static string ReasonText(AdjustmentReason reason) => reason switch
    {
        AdjustmentReason.Damage => "Damaged",
        AdjustmentReason.Spoilage => "Spoiled",
        AdjustmentReason.TheftOrLoss => "Theft or loss",
        AdjustmentReason.OwnUse => "Own use",
        _ => reason.ToString(),
    };

    internal static string Prefix(StockDocumentType type) => type switch
    {
        StockDocumentType.Opening => "OPN",
        StockDocumentType.Delivery => "DLV",
        StockDocumentType.Adjustment => "ADJ",
        StockDocumentType.Conversion => "CNV",
        _ => "CNT",
    };

    private static object Payload(StockDocument d, IReadOnlyList<StockMovement> movements) => new
    {
        d.Id,
        d.TenantId,
        d.BranchId,
        d.DeviceId,
        Type = d.Type.ToString(),
        d.Number,
        d.Supplier,
        d.Reference,
        Reason = d.Reason?.ToString(),
        d.Notes,
        d.ReversalOfId,
        d.PostedAt,
        d.PostedBy,
        d.ApprovedBy,
        Movements = movements.Select(m => new
        {
            m.Id,
            m.ProductId,
            Type = m.Type.ToString(),
            QuantityDelta = m.QuantityDelta.Value,
            m.UnitId,
            QuantityEntered = m.QuantityEntered.Value,
            UnitCost = m.UnitCost.Amount,
            m.ReversalOfId,
            Reason = m.Reason?.ToString(),
            m.OccurredAt,
        }),
    };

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
}
