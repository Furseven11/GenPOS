using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

/// <param name="SaleNumber">Claims: the number on the receipt or warranty card the customer brought.</param>
/// <param name="SoldOn">Claims: the date on it. The warranty is counted from here when no end date is given.</param>
/// <param name="WarrantyUntil">The last day written on the warranty card, when the app does not know the unit.</param>
public sealed record OpenJobCommand(JobKind Kind, string CustomerName, string? Phone, string ItemName, string? Serial, string Problem, string? Accessories,
    Guid? CustomerId = null, Guid? ProductId = null, string? SaleNumber = null, DateOnly? SoldOn = null, DateOnly? ReplaceUntil = null,
    DateOnly? WarrantyUntil = null, WarrantyBy? WarrantyBy = null, Guid? ApprovalId = null);

/// <param name="Type">Checking, SentToSupplier, BackFromSupplier, Ready, Cancelled or Note.</param>
/// <param name="Party">Where the unit is sent.</param>
public sealed record JobStepCommand(Guid JobId, JobEntryType Type, string? Note = null, string? Party = null, Guid? ApprovalId = null);

public sealed record JobLinesCommand(Guid JobId, IReadOnlyList<AgreedLineInput> Lines, string? Note = null, Guid? ApprovalId = null);

/// <param name="ProductId">Null = the same product.</param>
public sealed record SwapUnitCommand(Guid JobId, string? Serial, Guid? ProductId = null, string? Note = null, Guid? ApprovalId = null);

public enum SwapOutcome
{
    /// <summary>The same unit came back working.</summary>
    Repaired = 1,

    /// <summary>The supplier gave another unit.</summary>
    AnotherUnit = 2,

    /// <summary>The supplier credited the store, or the unit was written off.</summary>
    NoUnit = 3,
}

/// <param name="Serial">Serial of the other unit the supplier gave.</param>
public sealed record SettleSwapCommand(Guid JobId, SwapOutcome Outcome, string? Serial = null, string? Note = null, Guid? ApprovalId = null);

/// <param name="Late">An open claim past the 30 days a warranty repair should take.</param>
public sealed record JobRow(Guid Id, string Number, JobKind Kind, string CustomerName, string? Phone, string ItemName, string? Serial, JobStatus Status,
    string StatusText, string? SentTo, DateTimeOffset OpenedLocal, int AgeDays, bool Late, bool UnitOpen, decimal Total);

public sealed record JobStepView(DateTimeOffset LocalTime, string What, string? Detail, string? UserName);

public sealed record JobView(JobRow Row, string Problem, string? Accessories, string? SaleNumber, DateOnly? SoldOn, string? WarrantyText, bool CanReplaceNow,
    Guid? ProductId, bool ProductHasSerials, string? NewSerial, string? BillNumber, IReadOnlyList<AgreedLine> Lines, IReadOnlyList<JobStepView> Steps,
    bool IsOpen);

/// <summary>
/// Warranty claims and repairs (docs/SPRINT-14.md §2 and §6). A step moves the job, the unit's serial history and, for a unit
/// or part given free, the stock, together. Parts and labour the customer pays are billed by a normal sale at the till.
/// </summary>
public sealed class JobHandler(
    IAuthorizationService authorization,
    PermissionResolver resolver,
    GadgetSupport support,
    GadgetSales sales,
    SerialLedger ledger,
    ISerialRepository serials,
    IGadgetRepository gadgets,
    IStockRepository stock,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids)
{
    public const string ClaimPrefix = "CLM";
    public const string RepairPrefix = "REP";

    public async Task<IReadOnlyList<JobRow>> ListAsync(string? text = null, bool openOnly = true, int take = 200, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        return (await gadgets.ListJobsAsync(actor.BranchId, text, openOnly, Math.Clamp(take, 1, 500), cancellationToken)).Select(j => Row(j, place)).ToList();
    }

    public async Task<JobView> GetAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var job = await LoadAsync(actor, jobId, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        var product = job.ProductId is { } pid ? await support.ProductAsync(actor, pid, cancellationToken) : null;
        return new JobView(Row(job, place), job.Problem, job.Accessories, job.SaleNumber, job.SoldOn, job.Warranty?.StateOn(place.Today),
            job is { Kind: JobKind.Claim, IsOpen: true, Status: not JobStatus.AtSupplier }, job.ProductId,
            product is not null && product.SerialTracking != SerialTracking.None, job.NewSerial is { } ns ? GadgetSales.Split(ns).Display : null, job.BillNumber,
            job.Lines, job.Entries.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Select(e => new JobStepView(place.Local(e.OccurredAt),
                JobOrder.EntryName(e.Type), Detail(e), e.UserName)).ToList(), job.IsOpen);
    }

    /// <summary>The claim or repair as a cart, for the customer to pay at the till.</summary>
    public async Task<IReadOnlyList<CartLineInput>> CartAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var job = await LoadAsync(actor, jobId, cancellationToken);
        Rule(() => job.Check(JobEntryType.Released));
        return job.Total > 0 ? GadgetSupport.CartLines(job.Lines)
            : throw new ValidationException("Nothing to pay on this job. Release it here.");
    }

    public async Task<Guid> OpenAsync(OpenJobCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.JobsManage, command.ApprovalId, cancellationToken);
        await support.EnsureOnAsync(actor.TenantId, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        var (details, unit) = await DetailsAsync(actor, command, place.Today, cancellationToken);
        if (unit?.State == SerialState.InService)
        {
            throw new ValidationException($"{unit.UnitSerial.Display} is already here on another job.");
        }

        var now = support.Now;
        JobOrder? job = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, command.Kind == JobKind.Claim ? ClaimPrefix : RepairPrefix, ct);
            job = Rule(() => new JobOrder(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, number, details, now));
            gadgets.Add(job);
            await sales.AddAsync(actor, job, JobEntryType.Opened, now, ct);
            await UnitAsync(actor, job, SerialEntryType.TakenIn, null, now, ct);
            await auditLog.AppendAsync(Audit(actor, "jobs.opened", "job_order", job.Id, new { number, kind = job.Kind.ToString(), job.ItemName, job.Serial }), ct);
        }, cancellationToken);
        return job!.Id;
    }

    private async Task<(JobDetails Details, SerialUnit? Unit)> DetailsAsync(Actor actor, OpenJobCommand c, DateOnly today, CancellationToken ct)
    {
        var serial = string.IsNullOrWhiteSpace(c.Serial) ? null : Rule(() => UnitSerial.Normalize(c.Serial.Split(UnitSerial.Pair)[0].Split(" / ")[0]));
        SerialUnit? unit = null;
        if (serial is not null)
        {
            var found = await serials.FindAsync(actor.BranchId, serial, ct);
            unit = found.FirstOrDefault(u => u.ProductId == c.ProductId) ?? (c.ProductId is null && found.Count == 1 ? found[0] : null);
            serial = unit?.UnitSerial.Text ?? serial;
        }

        if (c.Kind == JobKind.Claim && unit is { State: SerialState.InStock or SerialState.SetAside or SerialState.Defective or SerialState.AtSupplier })
        {
            throw new ValidationException($"{unit.UnitSerial.Display} is {SerialLedger.Where(unit)} in this branch, not with a customer.");
        }

        var productId = unit?.ProductId ?? c.ProductId;
        var product = productId is { } pid ? await support.ProductAsync(actor, pid, ct) : null;
        var item = product?.Name ?? c.ItemName;
        if (c.Kind == JobKind.Repair)
        {
            return (new JobDetails(c.Kind, c.CustomerName, c.Phone, item, serial, c.Problem, c.Accessories, c.CustomerId, productId), unit);
        }

        var zone = (await support.PlaceAsync(actor, ct)).Zone;
        var soldOn = unit?.SoldAt is { } at ? StoreTime.Day(at, zone) : c.SoldOn;
        var number = unit?.SaleNumber ?? c.SaleNumber?.Trim();
        if (string.IsNullOrEmpty(number) || soldOn is null)
        {
            throw new ValidationException("A claim needs the receipt or the warranty card: enter its number and the date of sale.");
        }

        if (soldOn > today)
        {
            throw new ValidationException("The date of sale can't be in the future.");
        }

        var warranty = unit?.Warranty
            ?? (c.ReplaceUntil is not null || c.WarrantyUntil is not null ? new WarrantyDates(c.ReplaceUntil, c.WarrantyUntil, c.WarrantyBy ?? WarrantyBy.Store) : null)
            ?? (product is null ? null : (await support.WarrantyAsync(actor, product, ct))?.On(soldOn.Value))
            ?? throw new ValidationException("No warranty is known for this item. Enter the last day written on the warranty card, or open a repair.");
        if (!warranty.CoversOn(today))
        {
            throw new ValidationException($"The warranty ended on {WarrantyDates.Day(warranty.Last!.Value)}. Open it as a repair instead.");
        }

        return (new JobDetails(c.Kind, c.CustomerName, c.Phone, item, serial, c.Problem, c.Accessories, c.CustomerId, productId, unit?.SaleId, number, soldOn,
            warranty.ReplaceUntil, warranty.Until, warranty.By), unit);
    }

    public async Task StepAsync(JobStepCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Type is not (JobEntryType.Checking or JobEntryType.SentToSupplier or JobEntryType.BackFromSupplier or JobEntryType.Ready
            or JobEntryType.Cancelled or JobEntryType.Note))
        {
            throw new ValidationException("This step has its own button.");
        }

        var actor = await authorization.EnsureAsync(Permissions.JobsManage, command.ApprovalId, cancellationToken);
        var job = await LoadAsync(actor, command.JobId, cancellationToken);
        Rule(() => job.Check(command.Type));
        var serialStep = command.Type switch
        {
            JobEntryType.SentToSupplier => SerialEntryType.SentToSupplier,
            JobEntryType.BackFromSupplier => SerialEntryType.BackFromSupplier,
            JobEntryType.Cancelled => SerialEntryType.HandedBack,
            _ => (SerialEntryType?)null,
        };
        var now = support.Now;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await sales.AddAsync(actor, job, command.Type, now, ct, command.Note, command.Party);
            if (serialStep is { } type)
            {
                await UnitAsync(actor, job, type, command.Party, now, ct);
            }

            await auditLog.AppendAsync(Audit(actor, "jobs.step", "job_order", job.Id, new { job.Number, step = command.Type.ToString(), command.Party,
                command.Note }), ct);
        }, cancellationToken);
    }

    /// <summary>Writes the parts and labour. A stock part below the store's price needs the price right; a free one, the warranty right at release.</summary>
    public async Task SetLinesAsync(JobLinesCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var asked = authorization.RequireSignedIn();
        var job = await LoadAsync(asked, command.JobId, cancellationToken);
        var (lines, below) = await support.LinesAsync(asked, command.Lines, job.Lines, cancellationToken);
        var free = job.Kind == JobKind.Claim && lines.All(l => l.Price == 0);
        var actor = await ApprovalRules.EnsureAllAsync(authorization, resolver,
            below && !free ? [Permissions.SalesPriceOverride, Permissions.JobsManage] : [Permissions.JobsManage], command.ApprovalId, cancellationToken);
        Rule(() => job.Check(JobEntryType.Estimate));
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await sales.AddAsync(actor, job, JobEntryType.Estimate, support.Now, ct, command.Note, lines: lines);
            await auditLog.AppendAsync(Audit(actor, "jobs.lines", "job_order", job.Id, new { job.Number, job.Total, items = lines.Select(l => new { l.Sku, l.Quantity,
                l.Price }) }), ct);
        }, cancellationToken);
    }

    /// <summary>Hands the unit back when nothing is to be paid. Free parts leave the stock here and need the warranty right.</summary>
    public async Task ReleaseAsync(Guid jobId, string? note = null, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var job = await LoadAsync(authorization.RequireSignedIn(), jobId, cancellationToken);
        if (job.Total > 0)
        {
            throw new ValidationException($"₱{job.Total:#,##0.00} is to be paid. Take the payment at the till; that releases the job.");
        }

        var parts = job.Lines.Where(l => l.TracksStock).ToList();
        var actor = await ApprovalRules.EnsureAllAsync(authorization, resolver, parts.Count > 0 ? [Permissions.JobsReplace, Permissions.JobsManage]
            : [Permissions.JobsManage], approvalId, cancellationToken);
        Rule(() => job.Check(JobEntryType.Released));
        var changes = new List<SerialChange>();
        foreach (var part in parts)
        {
            var product = await support.ProductAsync(actor, part.ProductId, cancellationToken);
            if (product.SerialTracking == SerialTracking.None)
            {
                continue;
            }

            var units = await ledger.ReadAsync(actor.BranchId, product.Id, product.Name, product.SerialTracking, part.Serials, cancellationToken);
            SerialLedger.CheckCount(product.Name, units.Count, part.QuantityInBase, exact: true);
            await ledger.EnsureCanLeaveAsync(actor.BranchId, product.Id, product.Name, units, null, cancellationToken);
            changes.AddRange(units.Select(u => new SerialChange(product.Id, product.Sku, product.Name, u, SerialEntryType.GivenAsReplacement, job.SaleId ?? job.Id,
                job.SaleNumber ?? job.Number, job.CustomerName, $"Part used on {job.Number}", job.Warranty)));
        }

        var now = support.Now;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await sales.AddAsync(actor, job, JobEntryType.Released, now, ct, note);
            await UnitAsync(actor, job, SerialEntryType.HandedBack, null, now, ct);
            await ledger.RecordAsync(actor, now, changes, ct);
            await StockAsync(actor, job, parts.Select(p => (p.ProductId, p.UnitId, p.Quantity, -p.QuantityInBase)).ToList(), now, ct);
            await auditLog.AppendAsync(Audit(actor, "jobs.released", "job_order", job.Id, new { job.Number, freeParts = parts.Select(p => new { p.Sku, p.Quantity }) }),
                ct);
        }, cancellationToken);
    }

    /// <summary>
    /// Gives the customer another unit for a bad one (docs/SPRINT-14.md §2). Always needs the warranty right. No sale and no
    /// money: the new unit leaves the stock, keeps the first warranty dates, and the bad one stays with the store.
    /// </summary>
    public async Task SwapAsync(SwapUnitCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.JobsReplace, command.ApprovalId, cancellationToken);
        var job = await LoadAsync(actor, command.JobId, cancellationToken);
        Rule(() => job.Check(JobEntryType.Replaced));
        var product = await support.ProductAsync(actor, command.ProductId ?? job.ProductId ?? throw new ValidationException("Choose the product to give."),
            cancellationToken);
        if (product.Type != Domain.Catalog.ProductType.Stock)
        {
            throw new ValidationException($"{product.Name} is not a stock item.");
        }

        UnitSerial? unit = null;
        if (product.SerialTracking != SerialTracking.None)
        {
            var units = await ledger.ReadAsync(actor.BranchId, product.Id, product.Name, product.SerialTracking, [command.Serial ?? string.Empty], cancellationToken);
            SerialLedger.CheckCount(product.Name, units.Count, 1, exact: true);
            await ledger.EnsureCanLeaveAsync(actor.BranchId, product.Id, product.Name, units, null, cancellationToken);
            unit = units[0];
        }

        var held = (await support.HeldAsync(actor.BranchId, null, cancellationToken)).GetValueOrDefault(product.Id);
        var onHand = (await support.OnHandAsync(actor.BranchId, [product.Id], cancellationToken)).GetValueOrDefault(product.Id);
        if (onHand - held < 1)
        {
            throw new ValidationException($"No free {product.Name} in stock to give.");
        }

        var now = support.Now;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await sales.AddAsync(actor, job, JobEntryType.Replaced, now, ct, command.Note, newSerial: unit?.Text);
            await UnitAsync(actor, job, SerialEntryType.TakenOver, null, now, ct);
            if (unit is not null)
            {
                await ledger.RecordAsync(actor, now, [new SerialChange(product.Id, product.Sku, product.Name, unit, SerialEntryType.GivenAsReplacement,
                    job.SaleId ?? job.Id, job.SaleNumber ?? job.Number, job.CustomerName, job.Number, job.Warranty)], ct);
            }

            await StockAsync(actor, job, [(product.Id, product.BaseUnitId, 1, -1)], now, ct);
            await auditLog.AppendAsync(Audit(actor, "jobs.replaced", "job_order", job.Id, new { job.Number, product.Sku, oldSerial = job.Serial, newSerial = unit?.Text }),
                ct);
        }, cancellationToken);
    }

    /// <summary>What became of the bad unit the store kept.</summary>
    public async Task SettleAsync(SettleSwapCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.JobsReplace, command.ApprovalId, cancellationToken);
        var job = await LoadAsync(actor, command.JobId, cancellationToken);
        Rule(() => job.Check(JobEntryType.UnitSettled));
        if (!Enum.IsDefined(command.Outcome))
        {
            throw new ValidationException("Choose what came back.");
        }

        var product = job.ProductId is { } pid ? await support.ProductAsync(actor, pid, cancellationToken) : null;
        if (product is null && command.Outcome != SwapOutcome.NoUnit)
        {
            throw new ValidationException("This claim has no product, so record the returned unit as a delivery and settle this as no unit back.");
        }

        IReadOnlyList<UnitSerial> units = [];
        if (command.Outcome == SwapOutcome.AnotherUnit && product!.SerialTracking != SerialTracking.None)
        {
            units = await ledger.ReadAsync(actor.BranchId, product.Id, product.Name, product.SerialTracking, [command.Serial ?? string.Empty], cancellationToken);
            SerialLedger.CheckCount(product.Name, units.Count, 1, exact: true);
            await ledger.EnsureNotHereAsync(actor.BranchId, product.Id, product.Name, units, cancellationToken);
        }

        var text = command.Outcome switch
        {
            SwapOutcome.Repaired => "Same unit back in stock",
            SwapOutcome.AnotherUnit => $"Another unit in stock{(units.Count > 0 ? ": " + units[0].Display : string.Empty)}",
            _ => "No unit back",
        };
        var now = support.Now;
        var supplier = job.SentTo;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await sales.AddAsync(actor, job, JobEntryType.UnitSettled, now, ct, string.IsNullOrWhiteSpace(command.Note) ? text : $"{text}. {command.Note.Trim()}");
            await UnitAsync(actor, job, command.Outcome == SwapOutcome.Repaired ? SerialEntryType.BackInStock : SerialEntryType.Removed, supplier, now, ct);
            await ledger.RecordAsync(actor, now, units.Select(u => new SerialChange(product!.Id, product.Sku, product.Name, u, SerialEntryType.Registered, job.Id,
                job.Number, supplier)).ToList(), ct);
            if (command.Outcome != SwapOutcome.NoUnit)
            {
                await StockAsync(actor, job, [(product!.Id, product.BaseUnitId, 1, 1)], now, ct);
            }

            await auditLog.AppendAsync(Audit(actor, "jobs.unit_settled", "job_order", job.Id, new { job.Number, outcome = command.Outcome.ToString(),
                serial = units.FirstOrDefault()?.Text }), ct);
        }, cancellationToken);
    }

    public async Task<ReceiptDocument> SlipAsync(Guid jobId, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var job = await LoadAsync(actor, jobId, cancellationToken);
        return GadgetDocuments.Job(await support.PlaceAsync(actor, cancellationToken), job, job.Status == JobStatus.Released, width);
    }

    /// <summary>One line in the customer's unit history, when the unit is known by product and serial.</summary>
    private async Task UnitAsync(Actor actor, JobOrder job, SerialEntryType type, string? party, DateTimeOffset now, CancellationToken ct)
    {
        if (GadgetSales.UnitOf(job, type, party) is { } change
            && await support.ProductAsync(actor, change.ProductId, ct) is { SerialTracking: not SerialTracking.None } product)
        {
            await ledger.RecordAsync(actor, now, [change with { Sku = product.Sku, ProductName = product.Name }], ct);
        }
    }

    /// <summary>Stock given free or back from the supplier: positive in, negative out, in base units.</summary>
    private async Task StockAsync(Actor actor, JobOrder job, IReadOnlyList<(Guid ProductId, Guid UnitId, decimal Entered, decimal Delta)> lines,
        DateTimeOffset now, CancellationToken ct)
    {
        if (lines.Count == 0)
        {
            return;
        }

        var movements = new List<TransferMovementPayload>();
        foreach (var line in lines)
        {
            var balance = await stock.GetBalanceAsync(actor.BranchId, line.ProductId, ct);
            if (balance is null)
            {
                balance = new StockBalance(ids.NewId(), actor.TenantId, actor.BranchId, line.ProductId, now);
                stock.Add(balance);
            }

            var quantity = new Quantity(Math.Abs(line.Delta));
            Money cost;
            if (line.Delta < 0)
            {
                cost = balance.IssueOut(quantity, allowNegative: true, now);
            }
            else
            {
                // A unit from the supplier comes back at what the store gave away for it, so a swap costs nothing in the end.
                cost = (await stock.ListMovementsByDocumentAsync(job.Id, ct)).LastOrDefault(m => m.ProductId == line.ProductId && m.QuantityDelta.Value < 0)?.UnitCost
                       ?? balance.AverageCost;
                balance.ReceiveIn(quantity, cost, now);
            }

            var movement = new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, line.ProductId,
                line.Delta < 0 ? StockMovementType.WarrantyOut : StockMovementType.WarrantyIn, new Quantity(line.Delta), line.UnitId, new Quantity(line.Entered),
                cost, job.Id, null, null, now, actor.ApprovedBy);
            stock.Add(movement);
            movements.Add(TransferMovementPayload.From(movement));
        }

        var id = ids.NewId();
        await outbox.EnqueueAsync(GadgetEvents.Stock, "job_order", id, new GadgetStockPayload(id, job.Id, job.Number, actor.TenantId, actor.BranchId, actor.DeviceId,
            now, movements), ct);
    }

    private async Task<JobOrder> LoadAsync(Actor actor, Guid id, CancellationToken ct) =>
        await gadgets.GetJobAsync(id, ct) is { } job && job.TenantId == actor.TenantId && job.BranchId == actor.BranchId
            ? job
            : throw new ValidationException("Job order not found.");

    private static JobRow Row(JobOrder j, StorePlace place)
    {
        var age = j.AgeInDays(place.Now);
        return new JobRow(j.Id, j.Number, j.Kind, j.CustomerName, j.Phone, j.ItemName, j.Serial is { } s ? GadgetSales.Split(s).Display : null, j.Status,
            j.UnitOpen ? "Swapped, bad unit " + (j.SentTo is null ? "to settle" : "at the supplier") : JobOrder.StatusName(j.Status), j.SentTo,
            place.Local(j.OpenedAt), age, j is { Kind: JobKind.Claim, IsOpen: true } && age > JobOrder.RepairDays, j.UnitOpen, j.Total);
    }

    private static string? Detail(JobEntry e)
    {
        var parts = new List<string?>
        {
            e.Party,
            e.SaleNumber,
            e.NewSerial is { } s ? "SN " + GadgetSales.Split(s).Display : null,
            e.Type == JobEntryType.Estimate ? $"₱{AgreedLine.Total(e.Lines):#,##0.00}" : null,
            e.Note,
        };
        var text = string.Join(", ", parts.Where(p => p is not null));
        return text.Length == 0 ? null : text;
    }
}
