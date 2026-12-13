using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.Application.Purchasing;

/// <summary>Suppliers, what the store owes them, payments, adjustments and the supplier CSV.</summary>
public sealed class SupplierHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    ISupplierRepository suppliers,
    ISupplierLedgerRepository ledger,
    SupplierLedgerService ledgerService,
    IFieldProtector protector,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public const int MaxListRows = 2000;
    public const int RecentLines = 50;
    public const string CsvHeader = "code,name,contact_person,phone,address,tin,terms_days,notes,status";

    public async Task<Guid> AddAsync(AddSupplierCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SuppliersManage, command.ApprovalId, cancellationToken);
        var tin = await ProtectAsync(command.Details.Tin, cancellationToken);
        var now = clock.UtcNow;
        Supplier? supplier = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            supplier = await AddCoreAsync(actor, command.Code, command.Details, tin, now, ct);
        }, cancellationToken);
        return supplier!.Id;
    }

    private async Task<Supplier> AddCoreAsync(Actor actor, string? code, SupplierInput d, string? tin, DateTimeOffset now, CancellationToken ct)
    {
        var finalCode = string.IsNullOrWhiteSpace(code) ? await suppliers.NextCodeAsync(actor.TenantId, ct) : code.Trim().ToUpperInvariant();
        if (await suppliers.GetByCodeAsync(actor.TenantId, finalCode, ct) is not null)
        {
            throw new ValidationException($"Supplier code {finalCode} is already used.");
        }

        await EnsureNameFreeAsync(actor, d.Name, null, ct);
        var supplier = SupplierLedgerService.Rule(() => new Supplier(ids.NewId(), actor.TenantId, finalCode, d.Name, d.ContactPerson, d.Phone, d.Address,
            tin, d.TermsDays, d.Notes, now, actor.UserId));
        suppliers.Add(supplier);
        await outbox.EnqueueAsync(PurchasingEvents.SupplierSaved, "supplier", supplier.Id, Payload(supplier), ct);
        await auditLog.AppendAsync(new AuditEntry("supplier.created", "supplier", supplier.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
            actor.UserId, null, AuditJson.Of(new { supplier.Code, supplier.Name, supplier.TermsDays, approvedBy = actor.ApprovedBy })), ct);
        return supplier;
    }

    public async Task UpdateAsync(UpdateSupplierCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SuppliersManage, command.ApprovalId, cancellationToken);
        var tin = await ProtectAsync(command.Details.Tin, cancellationToken);
        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var s = await ledgerService.LoadAsync(actor, command.SupplierId, ct);
            await EnsureNameFreeAsync(actor, command.Details.Name, s.Id, ct);
            var before = new { s.Name, s.TermsDays, status = s.Status.ToString() };
            var d = command.Details;
            SupplierLedgerService.Rule(() =>
            {
                s.SetDetails(d.Name, d.ContactPerson, d.Phone, d.Address, tin, d.TermsDays, d.Notes, now);
                if (s.Status != command.Status)
                {
                    s.SetStatus(command.Status, now);
                }

                return true;
            });
            await outbox.EnqueueAsync(PurchasingEvents.SupplierSaved, "supplier", s.Id, Payload(s), ct);
            await auditLog.AppendAsync(new AuditEntry("supplier.updated", "supplier", s.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, AuditJson.Of(before), AuditJson.Of(new { s.Name, s.TermsDays, status = s.Status.ToString(), approvedBy = actor.ApprovedBy })),
                ct);
        }, cancellationToken);
    }

    /// <summary>Supplier picker on deliveries and purchase orders: active suppliers matching the text.</summary>
    public async Task<IReadOnlyList<SupplierPick>> SearchAsync(string? text, int take = 8, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SuppliersView, null, cancellationToken);
        var found = await suppliers.SearchAsync(actor.TenantId, text, Math.Clamp(take, 1, 50), includeInactive: false, cancellationToken);
        var balances = (await ledger.ListAccountsAsync(actor.BranchId, cancellationToken)).ToDictionary(a => a.SupplierId, a => a.Balance.Amount);
        return found.Select(s => new SupplierPick(s.Id, s.Code, s.Name, s.TermsDays, balances.GetValueOrDefault(s.Id))).ToList();
    }

    public async Task<IReadOnlyList<SupplierListRow>> ListAsync(string? text, bool owingOnly, bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SuppliersView, null, cancellationToken);
        var found = await suppliers.SearchAsync(actor.TenantId, text, MaxListRows, includeInactive, cancellationToken);
        var accounts = (await ledger.ListAccountsAsync(actor.BranchId, cancellationToken)).ToDictionary(a => a.SupplierId);
        var aging = await AgingAsync(actor, accounts.Values.Where(a => a.Balance > Money.Zero).Select(a => a.SupplierId).ToList(), cancellationToken);
        return found.Select(s =>
            {
                var a = accounts.GetValueOrDefault(s.Id);
                var g = aging.GetValueOrDefault(s.Id);
                return new SupplierListRow(s.Id, s.Code, s.Name, s.Phone, s.TermsDays, a?.Balance.Amount ?? 0, g?.Overdue ?? 0, g?.DueSoon ?? 0,
                    a?.LastDeliveryAt, s.Status);
            })
            .Where(r => !owingOnly || r.Balance > 0)
            .OrderByDescending(r => owingOnly ? r.Overdue : 0)
            .ThenByDescending(r => owingOnly ? r.Balance : 0)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private async Task<Dictionary<Guid, PayablesAging>> AgingAsync(Actor actor, IReadOnlyCollection<Guid> supplierIds, CancellationToken ct)
    {
        if (supplierIds.Count == 0)
        {
            return [];
        }

        var zone = await ledgerService.ZoneAsync(actor.BranchId, ct);
        var today = StoreTime.Day(clock.UtcNow, zone);
        var lines = await ledger.ListTransactionsForSuppliersAsync(actor.BranchId, supplierIds, ct);
        return lines.GroupBy(l => l.SupplierId).ToDictionary(g => g.Key, g => SupplierLedgerService.Aging(g, today));
    }

    public async Task<SupplierDetails> GetAsync(Guid supplierId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SuppliersView, null, cancellationToken);
        var s = await ledgerService.LoadAsync(actor, supplierId, cancellationToken);
        var zone = await ledgerService.ZoneAsync(actor.BranchId, cancellationToken);
        var today = StoreTime.Day(clock.UtcNow, zone);
        var lines = await ledger.ListTransactionsAsync(actor.BranchId, s.Id, cancellationToken);
        var aging = SupplierLedgerService.Aging(lines, today);
        var reversed = lines.Where(l => l.ReversalOfId is not null).Select(l => l.ReversalOfId!.Value).ToHashSet();
        var recent = lines.AsEnumerable().Reverse().Take(RecentLines).Select(l => new SupplierLedgerRow(l.Id, StoreTime.ToLocal(l.OccurredAt, zone), l.Type,
            Describe(l, reversed.Contains(l.Id)), l.ReferenceNumber, l.Amount.Amount, l.BalanceAfter.Amount, l.DueDate,
            l.Type == SupplierTransactionType.Payment && l.CashMovementId is null && !reversed.Contains(l.Id))).ToList();
        var tin = s.TinProtected is null ? null : await protector.UnprotectAsync(s.TinProtected, cancellationToken);
        return new SupplierDetails(s.Id, s.Code, s.Name, s.ContactPerson, s.Phone, s.Address, tin, s.TermsDays, s.Notes, s.Status, aging.Balance,
            aging.Overdue, aging.DueSoon, recent, s.RowVersion);
    }

    /// <summary>What the store owes all suppliers, overdue and due this week (dashboard, Home).</summary>
    public async Task<PayablesSummary> SummaryAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SuppliersView, null, cancellationToken);
        var accounts = await ledger.ListAccountsAsync(actor.BranchId, cancellationToken);
        var owed = accounts.Where(a => a.Balance > Money.Zero).ToList();
        var aging = await AgingAsync(actor, owed.Select(a => a.SupplierId).ToList(), cancellationToken);
        return new PayablesSummary(owed.Sum(a => a.Balance.Amount), aging.Values.Sum(a => a.Overdue), aging.Values.Sum(a => a.DueSoon), owed.Count);
    }

    /// <summary>Pays a supplier (cash from the drawer with a cash out, or another method). Returns the cash-out slip for printing.</summary>
    public async Task<(SupplierPaymentResult Result, ReceiptDocument? Slip)> PayAsync(PaySupplierCommand command, PaperWidth width,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Amount <= 0 || command.Amount != decimal.Round(command.Amount, 2))
        {
            throw new ValidationException("Enter the amount in pesos and centavos.");
        }

        var needed = command.Payment.FromDrawer ? new[] { Permissions.CashOut, Permissions.SuppliersPay } : [Permissions.SuppliersPay];
        var actor = await ApprovalRules.EnsureAllAsync(authorization, permissionResolver, needed, command.ApprovalId, cancellationToken);
        var supplier = await ledgerService.LoadAsync(actor, command.SupplierId, cancellationToken);
        var method = await ledgerService.MethodAsync(actor, command.Payment, cancellationToken);
        var shift = await ledgerService.DrawerAsync(actor, command.Payment, command.Amount, cancellationToken);
        SupplierPaymentResult? result = null;
        ReceiptDocument? slip = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var paid = await ledgerService.PayAsync(actor, supplier, new Money(command.Amount), method, command.Payment, shift, command.Note, width, ct);
            slip = paid.Slip;
            result = new SupplierPaymentResult(paid.Line.Id, paid.Number, paid.Line.BalanceAfter.Amount, paid.SlipNumber);
            await auditLog.AppendAsync(new AuditEntry("supplier.paid", "supplier", supplier.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { paid.Number, amount = command.Amount, method = method.Code, command.Payment.FromDrawer,
                    slip = paid.SlipNumber, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return (result!, slip);
    }

    /// <summary>Opening balance or correction (positive raises what the store owes).</summary>
    public async Task AdjustAsync(AdjustSupplierCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SuppliersPay, command.ApprovalId, cancellationToken);
        var supplier = await ledgerService.LoadAsync(actor, command.SupplierId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var line = await ledgerService.PostAsync(actor, supplier.Id, SupplierTransactionType.Adjustment, new Money(command.Amount),
                new SupplierReference("adjustment", null, null), null, null, command.Reason, null, null, null, ct);
            await auditLog.AppendAsync(new AuditEntry("supplier.adjusted", "supplier", supplier.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { amount = command.Amount, command.Reason, balance = line.BalanceAfter.Amount,
                    approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    /// <summary>Voids a payment made outside the drawer (a drawer payment's cash already left; put it back with a cash in).</summary>
    public async Task VoidPaymentAsync(VoidSupplierPaymentCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter why the payment is voided.");
        }

        var actor = await authorization.EnsureAsync(Permissions.SuppliersPay, command.ApprovalId, cancellationToken);
        var line = await ledger.GetTransactionAsync(command.TransactionId, cancellationToken);
        if (line is null || line.TenantId != actor.TenantId || line.BranchId != actor.BranchId || line.Type != SupplierTransactionType.Payment)
        {
            throw new ValidationException("Payment not found.");
        }

        if (line.CashMovementId is not null)
        {
            throw new ValidationException("This payment came from the drawer. Put the money back with a cash in, then adjust the balance.");
        }

        if ((await ledger.ListReversalsAsync(line.Id, cancellationToken)).Count > 0)
        {
            throw new ValidationException("This payment is already voided.");
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await ledgerService.PostAsync(actor, line.SupplierId, SupplierTransactionType.PaymentReversal, -line.Amount,
                new SupplierReference("supplier_payment_void", line.Id, line.ReferenceNumber), line.MethodCode, line.MethodName, command.Reason, line.Id,
                null, null, ct);
            await auditLog.AppendAsync(new AuditEntry("supplier.payment_voided", "supplier", line.SupplierId, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null, AuditJson.Of(new { line.ReferenceNumber, amount = -line.Amount.Amount, command.Reason,
                    approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    public async Task<ExportFile> ExportCsvAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SuppliersManage, null, cancellationToken);
        var list = await suppliers.SearchAsync(actor.TenantId, null, int.MaxValue, includeInactive: true, cancellationToken);
        var sb = new StringBuilder(CsvHeader).Append("\r\n");
        foreach (var s in list.OrderBy(s => s.Code, StringComparer.Ordinal))
        {
            var tin = s.TinProtected is null ? null : await protector.UnprotectAsync(s.TinProtected, cancellationToken);
            Csv.AppendRecord(sb, [s.Code, s.Name, s.ContactPerson, s.Phone, s.Address, tin, s.TermsDays?.ToString(CultureInfo.InvariantCulture), s.Notes,
                s.Status.ToString()]);
        }

        return new ExportFile($"suppliers-{clock.UtcNow:yyyyMMdd}.csv", sb.ToString(), list.Count);
    }

    /// <summary>Adds the suppliers of a CSV (same columns as the export). All or nothing; existing codes are refused.</summary>
    public async Task<int> ImportCsvAsync(string csv, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SuppliersManage, approvalId, cancellationToken);
        var rows = Csv.Parse(csv ?? string.Empty);
        if (rows.Count < 2)
        {
            throw new ValidationException("The file has no suppliers.");
        }

        var header = rows[0].Fields.Select(f => f.Trim().ToLowerInvariant()).ToList();
        int Col(string name) => header.IndexOf(name);
        if (Col("name") < 0)
        {
            throw new ValidationException("The file needs a name column.");
        }

        string? Get(IReadOnlyList<string> f, string name) => Col(name) is var i && i >= 0 && i < f.Count && !string.IsNullOrWhiteSpace(f[i]) ? f[i].Trim() : null;
        var inputs = new List<(int Line, string? Code, SupplierInput Details)>();
        foreach (var (line, f) in rows.Skip(1))
        {
            if (f.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            int? terms = null;
            if (Get(f, "terms_days") is { } t)
            {
                terms = int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                    ? n
                    : throw new ValidationException($"Line {line}: terms_days must be a whole number.");
            }

            inputs.Add((line, Get(f, "code"), new SupplierInput(Get(f, "name") ?? string.Empty, Get(f, "contact_person"), Get(f, "phone"),
                Get(f, "address"), Get(f, "tin"), terms, Get(f, "notes"))));
        }

        var protectedTins = new List<string?>();
        foreach (var i in inputs)
        {
            protectedTins.Add(await ProtectAsync(i.Details.Tin, cancellationToken));
        }

        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            for (var i = 0; i < inputs.Count; i++)
            {
                try
                {
                    await AddCoreAsync(actor, inputs[i].Code, inputs[i].Details, protectedTins[i], now, ct);
                }
                catch (ValidationException ex)
                {
                    throw new ValidationException($"Line {inputs[i].Line}: {ex.Message}", ex);
                }
            }
        }, cancellationToken);
        return inputs.Count;
    }

    internal static string Describe(SupplierTransaction l, bool reversed) => l.Type switch
    {
        SupplierTransactionType.Delivery => "Delivery" + (reversed ? " (reversed)" : string.Empty),
        SupplierTransactionType.Payment => $"Payment, {l.MethodName}{(l.CashMovementId is null ? string.Empty : " from drawer")}{(reversed ? " (voided)" : string.Empty)}",
        SupplierTransactionType.DeliveryReversal => "Delivery reversed",
        SupplierTransactionType.PaymentReversal => $"Payment voided: {l.Note}",
        _ => $"Adjustment: {l.Note}",
    };

    private async Task<string?> ProtectAsync(string? tin, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(tin) ? null : await protector.ProtectAsync(tin.Trim(), ct);

    private async Task EnsureNameFreeAsync(Actor actor, string name, Guid? self, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var same = (await suppliers.SearchAsync(actor.TenantId, name.Trim(), 20, includeInactive: true, ct))
            .FirstOrDefault(s => s.Id != self && string.Equals(s.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));
        if (same is not null)
        {
            throw new ValidationException($"{same.Name} ({same.Code}) already exists.");
        }
    }

    internal static object Payload(Supplier s) => new
    {
        s.Id, s.TenantId, s.Code, s.Name, s.ContactPerson, s.Phone, s.Address, s.TinProtected, s.TermsDays, s.Notes, Status = s.Status.ToString(),
        s.RowVersion, s.UpdatedAt,
    };
}
