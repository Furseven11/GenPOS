using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Purchasing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Purchasing;

/// <summary>A supplier's open deliveries after payments are applied oldest first.</summary>
public sealed record PayablesAging(decimal Balance, decimal Overdue, decimal DueSoon);

/// <summary>
/// Posts supplier ledger lines (balance projection + line + outbox event in the caller's unit of work) and supplier
/// payments, with the drawer cash out when paid from the drawer. Shared by deliveries and the supplier screen.
/// </summary>
public sealed class SupplierLedgerService(
    ISupplierRepository suppliers,
    ISupplierLedgerRepository ledger,
    ISalesSettingsRepository salesSettings,
    IBranchRepository branches,
    IDocumentNumberer numberer,
    ShiftHandler shifts,
    IOutboxWriter outbox,
    IIdGenerator ids,
    IClock clock)
{
    public const int DueSoonDays = 7;

    public async Task<Supplier> LoadAsync(Actor actor, Guid supplierId, CancellationToken ct)
    {
        var supplier = await suppliers.GetAsync(supplierId, ct);
        if (supplier is null || supplier.TenantId != actor.TenantId)
        {
            throw new ValidationException("Supplier not found.");
        }

        return supplier;
    }

    public async Task<TimeZoneInfo> ZoneAsync(Guid branchId, CancellationToken ct) => StoreTime.Zone((await branches.GetAsync(branchId, ct))?.TimeZone);

    /// <summary>The payment method for a supplier payment; refuses unknown methods and drawer payments that are not cash.</summary>
    public async Task<PaymentMethodSetting> MethodAsync(Actor actor, SupplierPaymentInput payment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(payment);
        var method = (await salesSettings.GetAsync(actor.TenantId, ct)).PaymentMethods
            .FirstOrDefault(m => m.Active && !m.IsAccount && string.Equals(m.Code, payment.MethodCode, StringComparison.OrdinalIgnoreCase))
            ?? throw new ValidationException("Choose how the supplier is paid.");
        if (payment.FromDrawer && !method.IsCash)
        {
            throw new ValidationException("Only cash can be paid from the drawer.");
        }

        return method;
    }

    /// <summary>Checks a drawer payment can be made (open shift with enough cash) before the unit of work.</summary>
    public async Task<CashSession?> DrawerAsync(Actor actor, SupplierPaymentInput? payment, decimal amount, CancellationToken ct) =>
        payment is { FromDrawer: true } ? await shifts.ShiftForCashOutAsync(actor, amount, ct) : null;

    /// <summary>Adds a ledger line, moves the balance and queues the sync event. Call inside the unit of work.</summary>
    public async Task<SupplierTransaction> PostAsync(Actor actor, Guid supplierId, SupplierTransactionType type, Money amount, SupplierReference reference,
        string? methodCode, string? methodName, string? note, Guid? reversalOfId, DateOnly? dueDate, Guid? cashMovementId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var account = await ledger.GetAccountAsync(actor.BranchId, supplierId, ct);
        if (account is null)
        {
            account = new SupplierAccount(ids.NewId(), actor.TenantId, actor.BranchId, supplierId, now);
            ledger.Add(account);
        }

        var line = Rule(() => account.Post(ids.NewId(), actor.DeviceId, actor.UserId, type, amount, reference, methodCode, methodName, note, reversalOfId,
            dueDate, cashMovementId, now, actor.ApprovedBy));
        ledger.Add(line);
        await outbox.EnqueueAsync(PurchasingEvents.LedgerPosted, "supplier_transaction", line.Id, new
        {
            line.Id, line.TenantId, line.BranchId, line.SupplierId, line.DeviceId, line.UserId, Type = type.ToString(), Amount = amount.Amount,
            BalanceAfter = line.BalanceAfter.Amount, line.ReferenceType, line.ReferenceId, line.ReferenceNumber, line.MethodCode, line.Note,
            line.ReversalOfId, line.DueDate, line.CashMovementId, line.OccurredAt, line.ApprovedBy,
        }, ct);
        return line;
    }

    /// <summary>
    /// Records a payment to a supplier (ledger line, number, and the drawer cash out when paid from the drawer). Call inside the
    /// unit of work, after <see cref="DrawerAsync"/> found the shift.
    /// </summary>
    public async Task<(SupplierTransaction Line, string Number, string? SlipNumber, ReceiptDocument? Slip)> PayAsync(Actor actor, Supplier supplier,
        Money amount, PaymentMethodSetting method, SupplierPaymentInput payment, CashSession? shift, string? note, PaperWidth width, CancellationToken ct)
    {
        var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, "SPY", ct);
        CashMovement? movement = null;
        CashSlipResult? slip = null;
        if (payment.FromDrawer)
        {
            var written = await shifts.WriteSlipAsync(actor, shift ?? throw new ValidationException("Open a shift to pay from the drawer."),
                CashMovementKind.CashOut, CashReason.SupplierPayment, -amount.Amount, $"{supplier.Name} {number}", width, ct);
            movement = written.Movement;
            slip = written.Result;
        }

        var line = await PostAsync(actor, supplier.Id, SupplierTransactionType.Payment, -amount, new SupplierReference("supplier_payment", null, number),
            method.Code, method.Name, string.Join(" · ", new[] { payment.Reference, note }.Where(x => !string.IsNullOrWhiteSpace(x))), null, null,
            movement?.Id, ct);
        return (line, number, slip?.Number, slip?.Slip);
    }

    /// <summary>Open deliveries after payments and credits are applied oldest first.</summary>
    public static PayablesAging Aging(IEnumerable<SupplierTransaction> lines, DateOnly today)
    {
        var open = new List<(decimal Left, DateOnly? Due)>();
        var credit = 0m;
        foreach (var l in lines.OrderBy(l => l.OccurredAt))
        {
            if (l.Amount > Money.Zero)
            {
                var amount = l.Amount.Amount;
                var used = Math.Min(credit, amount);
                credit -= used;
                if (amount - used > 0)
                {
                    open.Add((amount - used, l.DueDate));
                }
            }
            else
            {
                var pay = -l.Amount.Amount;
                for (var i = 0; i < open.Count && pay > 0; i++)
                {
                    var take = Math.Min(open[i].Left, pay);
                    open[i] = (open[i].Left - take, open[i].Due);
                    pay -= take;
                }

                credit += pay;
            }
        }

        var balance = open.Sum(o => o.Left) - credit;
        var overdue = open.Where(o => o.Due is { } d && d < today).Sum(o => o.Left);
        var soon = open.Where(o => o.Due is { } d && d >= today && d <= today.AddDays(DueSoonDays)).Sum(o => o.Left);
        return new PayablesAging(balance, overdue, soon);
    }

    internal static T Rule<T>(Func<T> change)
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
}
