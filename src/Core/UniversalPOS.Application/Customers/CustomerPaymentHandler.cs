using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Customers;

/// <summary>
/// Customer payments (full, partial or ahead), same-day payment voids and manager adjustments. Each writes the document,
/// the ledger line, the balance, outbox events and an audit entry in one unit of work.
/// </summary>
public sealed class CustomerPaymentHandler(
    IAuthorizationService authorization,
    CustomerLedgerService ledgerService,
    ICustomerLedgerRepository ledger,
    ISalesSettingsRepository salesSettings,
    IBranchRepository branches,
    IBusinessProfileRepository profiles,
    IUserRepository users,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock,
    Compliance.ComplianceService compliance,
    Cash.CashDrawer drawer)
{
    public const string PaymentPrefix = "PAY";
    public const string PaymentVoidPrefix = "PVD";

    public async Task<TakePaymentResult> TakePaymentAsync(TakePaymentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CustomersPayment, command.ApprovalId, cancellationToken);
        var customer = await ledgerService.LoadAsync(actor, command.CustomerId, cancellationToken);
        var settings = await salesSettings.GetAsync(actor.TenantId, cancellationToken);
        var method = settings.Method(command.MethodCode);
        if (method is null || !method.Active || method.IsAccount)
        {
            throw new ValidationException("Choose how the customer pays.");
        }

        var reference = string.IsNullOrWhiteSpace(command.Reference) ? null : command.Reference.Trim();
        if (method.RequiresReference && reference is null)
        {
            throw new ValidationException($"Enter the {method.Name} reference number.");
        }

        var now = clock.UtcNow;
        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        CustomerPayment? payment = null;
        CustomerTransaction? line = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, PaymentPrefix, ct);
            payment = Rule(() => new CustomerPayment(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, customer.Id, number,
                method.Code, method.Name, method.IsCash, new Money(command.Amount), new Money(method.IsCash ? command.Tendered : 0), reference,
                command.Remarks, now));
            ledger.Add(payment);
            drawer.Record(actor, shift, Domain.Cash.CashMovementKind.Payment, payment.Id, number,
                [new Cash.DrawerLine(method.Code, method.Name, method.IsCash, payment.Amount.Amount)], now);
            line = await ledgerService.PostAsync(actor, customer, CustomerTransactionType.Payment, -payment.Amount,
                new CustomerReference("payment", payment.Id, number), null, null, actor.ApprovedBy, ct);
            await outbox.EnqueueAsync(CustomerEvents.PaymentReceived, "customer_payment", payment.Id, PaymentPayload(payment), ct);
            await auditLog.AppendAsync(new AuditEntry("customer.payment", "customer", customer.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { number, amount = payment.Amount.Amount, method = method.Code, balance = line.BalanceAfter.Amount })),
                ct);
            var slip = await SlipAsync(actor, payment, customer, line, null, false, PaperWidth.Mm80, ct);
            await compliance.JournalAsync(actor, Compliance.DocumentTypes.Payment, payment.Id, number, slip, ct);
        }, cancellationToken);
        var p = payment!;
        return new TakePaymentResult(p.Id, p.Number, p.Amount.Amount, p.Change.Amount, line!.BalanceAfter.Amount, method.IsCash);
    }

    public async Task<string> VoidPaymentAsync(VoidPaymentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CustomersPaymentVoid, command.ApprovalId, cancellationToken);
        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter the reason for the void.");
        }

        var payment = await ledger.GetPaymentAsync(command.PaymentId, cancellationToken);
        if (payment is null || payment.TenantId != actor.TenantId || payment.BranchId != actor.BranchId)
        {
            throw new ValidationException("Payment not found.");
        }

        if (payment.Status != CustomerPaymentStatus.Received)
        {
            throw new ValidationException("This payment is already voided.");
        }

        var now = clock.UtcNow;
        var zone = await ledgerService.ZoneAsync(actor.BranchId, cancellationToken);
        if (StoreTime.Day(payment.OccurredAt, zone) != StoreTime.Day(now, zone))
        {
            throw new ValidationException("Only today's payments can be voided. Ask a manager for a balance adjustment instead.");
        }

        var original = await ledger.GetByReferenceAsync("payment", payment.Id, cancellationToken)
                       ?? throw new InvalidOperationException("The payment has no ledger line.");
        var customer = await ledgerService.LoadAsync(actor, payment.CustomerId, cancellationToken);
        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        var paidInCash = (await salesSettings.GetAsync(actor.TenantId, cancellationToken)).Method(payment.MethodCode)?.IsCash == true;
        CustomerPaymentVoid? paymentVoid = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, PaymentVoidPrefix, ct);
            paymentVoid = Rule(() => new CustomerPaymentVoid(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number,
                payment.Id, payment.Number, command.Reason, now, actor.ApprovedBy));
            Rule(() => payment.MarkVoided(paymentVoid.Id));
            ledger.Add(paymentVoid);
            drawer.Record(actor, shift, Domain.Cash.CashMovementKind.PaymentVoid, paymentVoid.Id, number,
                [new Cash.DrawerLine(payment.MethodCode, payment.MethodName, paidInCash, -payment.Amount.Amount)], now);
            await ledgerService.PostAsync(actor, customer, CustomerTransactionType.PaymentReversal, payment.Amount,
                new CustomerReference("payment_void", paymentVoid.Id, number), command.Reason, original.Id, actor.ApprovedBy, ct);
            var slip = await SlipAsync(actor, payment, customer, original, number, false, PaperWidth.Mm80, ct);
            await compliance.JournalAsync(actor, Compliance.DocumentTypes.PaymentVoid, paymentVoid.Id, number, slip, ct);
            await outbox.EnqueueAsync(CustomerEvents.PaymentVoided, "customer_payment_void", paymentVoid.Id, new
            {
                paymentVoid.Id,
                paymentVoid.TenantId,
                paymentVoid.BranchId,
                paymentVoid.DeviceId,
                paymentVoid.UserId,
                paymentVoid.Number,
                paymentVoid.PaymentId,
                paymentVoid.PaymentNumber,
                paymentVoid.Reason,
                paymentVoid.OccurredAt,
                paymentVoid.ApprovedBy,
            }, ct);
            await auditLog.AppendAsync(new AuditEntry("customer.payment_voided", "customer", customer.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null, AuditJson.Of(new { payment = payment.Number, voidNumber = number, amount = payment.Amount.Amount,
                    reason = command.Reason, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return paymentVoid!.Number;
    }

    /// <summary>Opening balance or correction (manager, with a reason). Positive raises what the customer owes.</summary>
    public async Task<decimal> AdjustAsync(AdjustBalanceCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.CustomersAdjust, command.ApprovalId, cancellationToken);
        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter the reason for the adjustment.");
        }

        var customer = await ledgerService.LoadAsync(actor, command.CustomerId, cancellationToken);
        CustomerTransaction? line = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            line = await ledgerService.PostAsync(actor, customer, CustomerTransactionType.Adjustment, new Money(Domain.Sales.SaleMath.Centavos(command.Amount)),
                new CustomerReference("adjustment", null, null), command.Reason, null, actor.ApprovedBy, ct);
            await auditLog.AppendAsync(new AuditEntry("customer.adjusted", "customer", customer.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { amount = line.Amount.Amount, reason = command.Reason, balance = line.BalanceAfter.Amount,
                    approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return line!.BalanceAfter.Amount;
    }

    /// <summary>Payment methods a customer can pay with (the till's list without "charge to account").</summary>
    public async Task<IReadOnlyList<Domain.Sales.PaymentMethodSetting>> ListMethodsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await salesSettings.GetAsync(actor.TenantId, cancellationToken)).PaymentMethods.Where(m => m.Active && !m.IsAccount).ToList();
    }

    /// <summary>The payment slip (any user who may see customers). A reprint is marked REPRINT.</summary>
    public async Task<ReceiptDocument> GetSlipAsync(Guid paymentId, PaperWidth width, bool reprint = false, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.CustomersView, null, cancellationToken);
        var payment = await ledger.GetPaymentAsync(paymentId, cancellationToken);
        if (payment is null || payment.TenantId != actor.TenantId || payment.BranchId != actor.BranchId)
        {
            throw new ValidationException("Payment not found.");
        }

        var customer = await ledgerService.LoadAsync(actor, payment.CustomerId, cancellationToken);
        var line = await ledger.GetByReferenceAsync("payment", payment.Id, cancellationToken)
                   ?? throw new InvalidOperationException("The payment has no ledger line.");
        var voidNumber = payment.Status == CustomerPaymentStatus.Voided ? (await ledger.GetPaymentVoidAsync(payment.Id, cancellationToken))?.Number : null;
        var slip = await SlipAsync(actor, payment, customer, line, voidNumber, reprint, width, cancellationToken);
        if (reprint)
        {
            await unitOfWork.ExecuteAsync(async ct =>
            {
                await auditLog.AppendAsync(new AuditEntry("customer.payment_reprinted", "customer", customer.Id,
                    actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, null, AuditJson.Of(new { payment = payment.Number })), ct);
                await compliance.JournalAsync(actor, Compliance.DocumentTypes.Reprint, payment.Id, payment.Number, slip, ct);
            }, cancellationToken);
        }

        return slip;
    }

    private async Task<ReceiptDocument> SlipAsync(Actor actor, CustomerPayment payment, Customer customer, CustomerTransaction line, string? voidNumber,
        bool reprint, PaperWidth width, CancellationToken ct)
    {
        var branch = await branches.GetAsync(actor.BranchId, ct);
        var profile = await profiles.GetByTenantAsync(actor.TenantId, ct);
        var cashier = (await users.GetAsync(payment.UserId, ct))?.DisplayName ?? "?";
        var zone = StoreTime.Zone(branch?.TimeZone);
        return CustomerDocuments.PaymentSlip(new PaymentSlipData(profile?.DisplayName ?? "Store", branch?.Name ?? string.Empty, branch?.Address,
            payment, customer.Code, customer.Name, line.BalanceAfter.Amount - line.Amount.Amount, line.BalanceAfter.Amount, cashier,
            StoreTime.ToLocal(payment.OccurredAt, zone), voidNumber, reprint ? StoreTime.ToLocal(clock.UtcNow, zone) : null,
            await compliance.RegistrationAsync(payment.DeviceId, payment.OccurredAt, ct)), width);
    }

    private static object PaymentPayload(CustomerPayment p) => new
    {
        p.Id,
        p.TenantId,
        p.BranchId,
        p.DeviceId,
        p.UserId,
        p.CustomerId,
        p.Number,
        p.MethodCode,
        p.MethodName,
        Amount = p.Amount.Amount,
        Tendered = p.Tendered.Amount,
        Change = p.Change.Amount,
        p.Reference,
        p.Remarks,
        p.OccurredAt,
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
