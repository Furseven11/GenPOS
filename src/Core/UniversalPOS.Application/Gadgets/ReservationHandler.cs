using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

/// <param name="Tendered">Cash handed over, for the change.</param>
public sealed record DepositInput(decimal Amount, string MethodCode, decimal Tendered = 0, string? Reference = null);

/// <param name="QuotationId">Made from this quotation: its prices may be kept while they hold.</param>
public sealed record CreateReservationCommand(bool IsPreOrder, Guid? CustomerId, string CustomerName, string? Phone, IReadOnlyList<AgreedLineInput> Lines,
    DateOnly? Date, string? Notes, DepositInput Deposit, Guid? QuotationId = null, Guid? ApprovalId = null);

public sealed record AddDepositCommand(Guid ReservationId, DepositInput Deposit, Guid? ApprovalId = null);

/// <param name="Amount">To give back now; 0 when cancelling with nothing returned.</param>
/// <param name="Cancel">Ends the reservation; what is not given back is kept by the store under its own rule.</param>
public sealed record GiveBackCommand(Guid ReservationId, decimal Amount, string MethodCode, string Reason, bool Cancel, string? Reference = null,
    Guid? ApprovalId = null);

public sealed record DepositResult(Guid ReservationId, string Number, Guid EntryId, string? SlipNumber, decimal Change, bool OpenDrawer);

public sealed record ReservationRow(Guid Id, string Number, bool IsPreOrder, string CustomerName, string? Phone, string Items, ReservationStatus Status,
    DateOnly Date, bool Overdue, decimal Total, decimal Balance, decimal ToPay, DateTimeOffset CreatedLocal);

public sealed record ReservationStepView(Guid Id, DateTimeOffset LocalTime, string What, decimal Amount, string? Detail, string? UserName, bool HasSlip);

public sealed record ReservationView(ReservationRow Row, IReadOnlyList<AgreedLine> Lines, string? Rule, string? Notes, decimal Kept, string? SaleNumber,
    IReadOnlyList<ReservationStepView> Steps);

/// <summary>
/// Deposits, reservations and pre-orders (docs/SPRINT-14.md §4). The deposit goes into the drawer like a customer payment and
/// is journaled; the sale is made only at pick-up.
/// </summary>
public sealed class ReservationHandler(
    IAuthorizationService authorization,
    PermissionResolver resolver,
    GadgetSupport support,
    GadgetSales sales,
    SerialLedger ledger,
    IGadgetRepository gadgets,
    ISalesSettingsRepository salesSettings,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IIdGenerator ids,
    Compliance.ComplianceService compliance,
    Cash.CashDrawer drawer)
{
    public const string ReservationPrefix = "RSV";
    public const string DepositPrefix = "DEP";
    public const string DepositBackPrefix = "DPR";

    public async Task<IReadOnlyList<ReservationRow>> ListAsync(string? text = null, bool openOnly = true, int take = 200,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        return (await gadgets.ListReservationsAsync(actor.BranchId, text, openOnly, Math.Clamp(take, 1, 500), cancellationToken)).Select(r => Row(r, place)).ToList();
    }

    public async Task<ReservationView> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var r = await LoadAsync(actor, id, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        return new ReservationView(Row(r, place), r.Lines, r.Rule, r.Notes, r.Kept.Amount, r.SaleNumber,
            r.Entries.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Select(e => new ReservationStepView(e.Id, place.Local(e.OccurredAt),
                Reservation.EntryName(e.Type), e.Amount.Amount, string.Join(", ", new[] { e.Number, e.MethodName, e.Reference,
                    e.Date is { } d ? WarrantyDates.Day(d) : null, e.Note }.Where(x => x is not null)), e.UserName,
                e.Type is ReservationEntryType.Deposit or ReservationEntryType.Refund)).ToList());
    }

    /// <summary>The reserved items as a cart, for the balance to be paid at the till.</summary>
    public async Task<IReadOnlyList<CartLineInput>> CartAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var r = await LoadAsync(actor, id, cancellationToken);
        Rule(r.CheckOpen);
        return GadgetSupport.CartLines(r.Lines);
    }

    /// <summary>Ways to pay or refund a deposit: the till's list without charge to account, deposit and installment.</summary>
    public async Task<IReadOnlyList<PaymentMethodSetting>> ListMethodsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await salesSettings.GetAsync(actor.TenantId, cancellationToken)).PaymentMethods.Where(m => m.Active && Direct(m)).ToList();
    }

    private static bool Direct(PaymentMethodSetting m) =>
        !m.IsAccount && m.Code is not (PaymentMethodSetting.DepositCode or PaymentMethodSetting.InstallmentCode);

    public async Task<DepositResult> CreateAsync(CreateReservationCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Deposit);
        var asked = authorization.RequireSignedIn();
        await support.EnsureOnAsync(asked.TenantId, cancellationToken);
        var place = await support.PlaceAsync(asked, cancellationToken);
        var quotation = command.QuotationId is { } qid && await gadgets.GetQuotationAsync(qid, cancellationToken) is { } q && q.TenantId == asked.TenantId
            && q.PricesHoldOn(place.Today) ? q : null;
        var (lines, below) = await support.LinesAsync(asked, command.Lines, quotation?.Lines, cancellationToken);
        var actor = await ApprovalRules.EnsureAllAsync(authorization, resolver,
            below ? [Permissions.SalesPriceOverride, Permissions.ReservationsManage] : [Permissions.ReservationsManage], command.ApprovalId, cancellationToken);
        var (method, reference) = await MethodAsync(actor, command.Deposit.MethodCode, command.Deposit.Reference, cancellationToken);
        var settings = await support.SettingsAsync(actor.TenantId, cancellationToken);
        var date = command.Date ?? place.Today.AddDays(settings.ReservationDays);
        if (date < place.Today)
        {
            throw new ValidationException("Choose a day from today on.");
        }

        if (command.IsPreOrder)
        {
            // Nothing is here yet, so no unit can be set aside.
            lines = lines.Select(l => l with { Serials = null }).ToList();
        }
        else
        {
            await EnsureFreeAsync(actor, lines, cancellationToken);
        }

        var now = support.Now;
        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        Reservation? r = null;
        ReservationEntry? entry = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, ReservationPrefix, ct);
            r = Rule(() => new Reservation(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, number, command.IsPreOrder, command.CustomerId,
                command.CustomerName, command.Phone, lines, date, settings.DepositRule, command.Notes, now));
            entry = await DepositAsync(actor, place, r, command.Deposit, method, reference, shift, now, ct);
            gadgets.Add(r);
            if (!r.IsPreOrder)
            {
                await ledger.RecordAsync(actor, now, GadgetSales.Units(r).ToList(), ct);
            }

            await auditLog.AppendAsync(Audit(actor, "reservations.created", "reservation", r.Id, new { number, r.IsPreOrder, r.CustomerName, r.Total,
                deposit = entry.Amount.Amount, method = method.Code }), ct);
        }, cancellationToken);
        return Result(r!, entry!, method, command.Deposit);
    }

    /// <summary>Items kept for a customer must be here and not already kept for another one.</summary>
    private async Task EnsureFreeAsync(Actor actor, IReadOnlyList<AgreedLine> lines, CancellationToken ct)
    {
        var wanted = lines.Where(l => l.TracksStock).GroupBy(l => l.ProductId).ToList();
        var held = await support.HeldAsync(actor.BranchId, null, ct);
        var onHand = await support.OnHandAsync(actor, wanted.Select(g => g.Key).ToList(), ct);
        foreach (var group in wanted)
        {
            var free = onHand.GetValueOrDefault(group.Key) - held.GetValueOrDefault(group.Key);
            if (group.Sum(l => l.QuantityInBase) > free)
            {
                throw new ValidationException($"{group.First().Name}: only {Math.Max(0, free):0.###} free in stock. Make it a pre-order if it still has to arrive.");
            }

            foreach (var line in group.Where(l => l.Serials is not null))
            {
                await ledger.EnsureCanLeaveAsync(actor.BranchId, line.ProductId, line.Name, line.Serials!.Select(GadgetSales.Split), null, ct);
            }
        }
    }

    public async Task<DepositResult> AddDepositAsync(AddDepositCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Deposit);
        var actor = await authorization.EnsureAsync(Permissions.ReservationsManage, command.ApprovalId, cancellationToken);
        var r = await LoadAsync(actor, command.ReservationId, cancellationToken);
        var (method, reference) = await MethodAsync(actor, command.Deposit.MethodCode, command.Deposit.Reference, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        var now = support.Now;
        ReservationEntry? entry = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            entry = await DepositAsync(actor, place, r, command.Deposit, method, reference, shift, now, ct);
            await auditLog.AppendAsync(Audit(actor, "reservations.deposit", "reservation", r.Id, new { r.Number, amount = entry.Amount.Amount, method = method.Code,
                slip = entry.Number }), ct);
        }, cancellationToken);
        return Result(r, entry!, method, command.Deposit);
    }

    private async Task<ReservationEntry> DepositAsync(Actor actor, StorePlace place, Reservation r, DepositInput input, PaymentMethodSetting method, string? reference,
        CashSession? shift, DateTimeOffset now, CancellationToken ct)
    {
        Rule(() => r.CheckDeposit(input.Amount));
        if (method.IsCash && input.Tendered != 0 && input.Tendered < input.Amount)
        {
            throw new ValidationException("The cash received is less than the deposit.");
        }

        var slip = await numberer.NextAsync(actor.BranchId, actor.DeviceId, DepositPrefix, ct);
        var entry = await sales.AddAsync(actor, r, ReservationEntryType.Deposit, input.Amount, now, ct, number: slip, method: method, reference: reference);
        drawer.Record(actor, shift, CashMovementKind.Payment, entry.Id, slip, [new Cash.DrawerLine(method.Code, method.Name, method.IsCash, input.Amount)], now,
            $"Deposit {r.Number}");
        await compliance.JournalAsync(actor, Compliance.DocumentTypes.Payment, entry.Id, slip,
            GadgetDocuments.Deposit(place, r, entry, method.IsCash ? input.Tendered : 0, entry.UserName ?? "?", PaperWidth.Mm80, null,
                await compliance.RegistrationAsync(actor.DeviceId, entry.OccurredAt, ct)), ct);
        return entry;
    }

    /// <summary>Gives money back, and with Cancel ends the reservation and frees its units.</summary>
    public async Task<DepositResult> GiveBackAsync(GiveBackCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter the reason.");
        }

        var actor = await authorization.EnsureAsync(Permissions.ReservationsRefund, command.ApprovalId, cancellationToken);
        var r = await LoadAsync(actor, command.ReservationId, cancellationToken);
        Rule(r.CheckOpen);
        var held = r.Balance.Amount;
        if (command.Amount < 0 || command.Amount > held || (command.Amount == 0 && !command.Cancel))
        {
            throw new ValidationException($"The store holds ₱{held:#,##0.00}. Enter an amount up to that.");
        }

        var refund = command.Amount > 0;
        var (method, reference) = refund ? await MethodAsync(actor, command.MethodCode, command.Reference, cancellationToken) : (null, null);
        var place = await support.PlaceAsync(actor, cancellationToken);
        var shift = refund ? await drawer.ShiftAsync(actor, cancellationToken) : null;
        var now = support.Now;
        ReservationEntry? entry = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (refund)
            {
                var slip = await numberer.NextAsync(actor.BranchId, actor.DeviceId, DepositBackPrefix, ct);
                entry = await sales.AddAsync(actor, r, ReservationEntryType.Refund, command.Amount, now, ct, number: slip, method: method, reference: reference,
                    note: command.Reason);
                drawer.Record(actor, shift, CashMovementKind.PaymentVoid, entry.Id, slip,
                    [new Cash.DrawerLine(method!.Code, method.Name, method.IsCash, -command.Amount)], now, $"Deposit back {r.Number}");
                await compliance.JournalAsync(actor, Compliance.DocumentTypes.PaymentVoid, entry.Id, slip,
                    GadgetDocuments.Deposit(place, r, entry, 0, entry.UserName ?? "?", PaperWidth.Mm80, null,
                        await compliance.RegistrationAsync(actor.DeviceId, entry.OccurredAt, ct)), ct);
            }

            if (command.Cancel)
            {
                if (held > command.Amount)
                {
                    await sales.AddAsync(actor, r, ReservationEntryType.Kept, held - command.Amount, now, ct, note: command.Reason);
                }

                var holding = r.HoldsStock;
                entry = await sales.AddAsync(actor, r, ReservationEntryType.Cancelled, 0, now, ct, note: command.Reason) is var ended && entry is null ? ended : entry;
                if (holding)
                {
                    await ledger.RecordAsync(actor, now, GadgetSales.Units(r).Select(u => u with { Type = SerialEntryType.Freed }).ToList(), ct);
                }
            }

            await auditLog.AppendAsync(Audit(actor, command.Cancel ? "reservations.cancelled" : "reservations.refunded", "reservation", r.Id, new { r.Number,
                givenBack = command.Amount, kept = command.Cancel ? held - command.Amount : 0, command.Reason }), ct);
        }, cancellationToken);
        return new DepositResult(r.Id, r.Number, entry!.Id, refund ? entry.Number : null, 0, refund && method!.IsCash);
    }

    public async Task MoveDateAsync(Guid id, DateOnly date, string? note = null, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ReservationsManage, approvalId, cancellationToken);
        var r = await LoadAsync(actor, id, cancellationToken);
        Rule(r.CheckOpen);
        if (date < (await support.PlaceAsync(actor, cancellationToken)).Today)
        {
            throw new ValidationException("Choose a day from today on.");
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await sales.AddAsync(actor, r, ReservationEntryType.NewDate, 0, support.Now, ct, note: note, date: date);
            await auditLog.AppendAsync(Audit(actor, "reservations.new_date", "reservation", r.Id, new { r.Number, date }), ct);
        }, cancellationToken);
    }

    /// <summary>The slip of one deposit or refund. A reprint is marked and journaled.</summary>
    public async Task<ReceiptDocument> SlipAsync(Guid id, Guid entryId, PaperWidth width, decimal tendered = 0, bool reprint = false,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var r = await LoadAsync(actor, id, cancellationToken);
        var entry = r.Entries.FirstOrDefault(e => e.Id == entryId && e.Type is ReservationEntryType.Deposit or ReservationEntryType.Refund)
                    ?? throw new ValidationException("Slip not found.");
        var slip = GadgetDocuments.Deposit(await support.PlaceAsync(actor, cancellationToken), r, entry, tendered, entry.UserName ?? "?", width,
            reprint ? support.Now : null,
            await compliance.RegistrationAsync(r.DeviceId, entry.OccurredAt, cancellationToken));
        if (reprint)
        {
            await unitOfWork.ExecuteAsync(async ct =>
            {
                await auditLog.AppendAsync(Audit(actor, "reservations.slip_reprinted", "reservation", r.Id, new { r.Number, slip = entry.Number }), ct);
                await compliance.JournalAsync(actor, Compliance.DocumentTypes.Reprint, entry.Id, entry.Number ?? r.Number, slip, ct);
            }, cancellationToken);
        }

        return slip;
    }

    private async Task<(PaymentMethodSetting Method, string? Reference)> MethodAsync(Actor actor, string code, string? reference, CancellationToken ct)
    {
        var method = (await salesSettings.GetAsync(actor.TenantId, ct)).Method(code);
        if (method is not { Active: true } || !Direct(method))
        {
            throw new ValidationException("Choose how the money is paid.");
        }

        reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        return method.RequiresReference && reference is null ? throw new ValidationException($"Enter the {method.Name} reference number.") : (method, reference);
    }

    private async Task<Reservation> LoadAsync(Actor actor, Guid id, CancellationToken ct) =>
        await gadgets.GetReservationAsync(id, ct) is { } r && r.TenantId == actor.TenantId && r.BranchId == actor.BranchId
            ? r
            : throw new ValidationException("Reservation not found.");

    private static DepositResult Result(Reservation r, ReservationEntry entry, PaymentMethodSetting method, DepositInput input) =>
        new(r.Id, r.Number, entry.Id, entry.Number, method.IsCash ? Math.Max(0, input.Tendered - input.Amount) : 0, method.IsCash);

    private static ReservationRow Row(Reservation r, StorePlace place) => new(r.Id, r.Number, r.IsPreOrder, r.CustomerName, r.Phone,
        string.Join(", ", r.Lines.Select(l => l.Quantity == 1 ? l.Name : $"{l.Quantity:0.###} {l.Name}")), r.Status, r.Date,
        r.Status == ReservationStatus.Open && r.Date < place.Today, r.Total, r.Balance.Amount, r.ToPay, place.Local(r.CreatedAt));
}
