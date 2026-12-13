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
using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Expenses;

public static class ExpenseEvents
{
    public const string Recorded = "expense.recorded";
    public const string Voided = "expense.voided";
    public const string SettingsUpdated = "expense.settings_updated";
}

/// <param name="SpentOn">Store-local day the money was spent; null = today.</param>
/// <param name="MethodName">Outside the drawer: how it was paid (GCash, bank, owner's cash …).</param>
public sealed record RecordExpenseCommand(DateOnly? SpentOn, string CategoryCode, string Description, decimal Amount, ExpensePaidFrom PaidFrom,
    string? MethodName, string? Reference, string? PhotoFile, Guid? ApprovalId = null);

public sealed record CategoriseExpenseCommand(Guid CashMovementId, string CategoryCode, string Description, Guid? ApprovalId = null);

public sealed record VoidExpenseCommand(Guid ExpenseId, string Reason, Guid? ApprovalId = null);

public sealed record ExpenseResult(Guid ExpenseId, string Number, string? CashSlipNumber, ReceiptDocument? CashSlip);

public sealed record ExpenseRow(Guid Id, string Number, DateOnly SpentOn, string CategoryCode, string CategoryName, string Description, decimal Amount,
    string PaidWith, string? Reference, string? PhotoFile, ExpenseStatus Status, string? VoidReason, string UserName);

/// <summary>A Sprint 07 "expense" cash out that no expense record covers yet.</summary>
public sealed record UncategorisedExpense(Guid CashMovementId, DateTimeOffset LocalTime, string SlipNumber, decimal Amount, string? Note, string UserName);

public sealed record ExpenseCategoryTotal(string Code, string Name, decimal Amount, int Count);

public sealed record ExpenseList(IReadOnlyList<ExpenseRow> Rows, IReadOnlyList<UncategorisedExpense> Uncategorised,
    IReadOnlyList<ExpenseCategoryTotal> ByCategory, decimal Total);

public sealed record SaveExpenseSettingsCommand(ExpenseSettings Settings, Guid? ApprovalId = null);

/// <summary>Expenses: record (from the drawer with a cash out, or from outside), categorise drawer expenses, void, list, categories.</summary>
public sealed class ExpenseHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    IExpenseRepository expenses,
    IExpenseSettingsRepository settings,
    ICashRepository cash,
    ShiftHandler shifts,
    CashSupport support,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<ExpenseResult> RecordAsync(RecordExpenseCommand command, PaperWidth width, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var needed = command.PaidFrom == ExpensePaidFrom.Drawer ? new[] { Permissions.CashOut, Permissions.ExpensesRecord } : [Permissions.ExpensesRecord];
        var actor = await ApprovalRules.EnsureAllAsync(authorization, permissionResolver, needed, command.ApprovalId, cancellationToken);
        var category = (await settings.GetAsync(actor.TenantId, cancellationToken)).Find(command.CategoryCode) is { Active: true } c
            ? c
            : throw new ValidationException("Choose a category.");
        if (command.Amount <= 0 || command.Amount != decimal.Round(command.Amount, 2))
        {
            throw new ValidationException("Enter the amount in pesos and centavos.");
        }

        var zone = await support.ZoneAsync(actor, cancellationToken);
        var today = StoreTime.Day(clock.UtcNow, zone);
        var spentOn = command.SpentOn ?? today;
        if (spentOn > today)
        {
            throw new ValidationException("The day spent can't be in the future.");
        }

        var shift = command.PaidFrom == ExpensePaidFrom.Drawer ? await shifts.ShiftForCashOutAsync(actor, command.Amount, cancellationToken) : null;
        if (shift is not null && spentOn != today)
        {
            throw new ValidationException("Money from the drawer is spent today. Record an earlier expense as paid outside the drawer.");
        }

        ExpenseResult? result = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, "EXP", ct);
            CashSlipResult? slip = null;
            CashMovement? movement = null;
            if (shift is not null)
            {
                (slip, movement) = await shifts.WriteSlipAsync(actor, shift, CashMovementKind.CashOut, CashReason.Expense, -command.Amount,
                    $"{category.Name}: {command.Description}".Trim(), width, ct);
            }

            var expense = Rule(() => new Expense(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number, spentOn, category,
                command.Description, new Money(command.Amount), command.PaidFrom, shift is null ? command.MethodName : "Cash from drawer",
                command.Reference, command.PhotoFile, movement?.Id, clock.UtcNow, actor.ApprovedBy));
            await AddAsync(actor, expense, ct);
            result = new ExpenseResult(expense.Id, number, slip?.Number, slip?.Slip);
        }, cancellationToken);
        return result!;
    }

    /// <summary>Turns a Sprint 07 "expense" cash out into an expense with a category (no new cash movement).</summary>
    public async Task<Guid> CategoriseAsync(CategoriseExpenseCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.ExpensesRecord, command.ApprovalId, cancellationToken);
        var category = (await settings.GetAsync(actor.TenantId, cancellationToken)).Find(command.CategoryCode) is { Active: true } c
            ? c
            : throw new ValidationException("Choose a category.");
        var movement = await cash.GetMovementAsync(command.CashMovementId, cancellationToken);
        if (movement is null || movement.BranchId != actor.BranchId || movement.Kind != CashMovementKind.CashOut || movement.Reason != CashReason.Expense)
        {
            throw new ValidationException("Drawer expense not found.");
        }

        if ((await expenses.ListLinkedMovementsAsync([movement.Id], cancellationToken)).Count > 0)
        {
            throw new ValidationException("This drawer expense already has a category.");
        }

        var zone = await support.ZoneAsync(actor, cancellationToken);
        Expense? expense = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, "EXP", ct);
            expense = Rule(() => new Expense(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, movement.UserId, number,
                StoreTime.Day(movement.OccurredAt, zone), category, command.Description, -movement.Amount, ExpensePaidFrom.Drawer, "Cash from drawer",
                movement.DocumentNumber, null, movement.Id, clock.UtcNow, actor.ApprovedBy ?? actor.UserId));
            await AddAsync(actor, expense, ct);
        }, cancellationToken);
        return expense!.Id;
    }

    private async Task AddAsync(Actor actor, Expense expense, CancellationToken ct)
    {
        expenses.Add(expense);
        await outbox.EnqueueAsync(ExpenseEvents.Recorded, "expense", expense.Id, new
        {
            expense.Id, expense.TenantId, expense.BranchId, expense.DeviceId, expense.UserId, expense.Number, expense.SpentOn, expense.CategoryCode,
            expense.CategoryName, expense.Description, Amount = expense.Amount.Amount, PaidFrom = expense.PaidFrom.ToString(), expense.MethodName,
            expense.Reference, expense.CashMovementId, expense.OccurredAt, expense.ApprovedBy,
        }, ct);
        await auditLog.AppendAsync(new AuditEntry("expense.recorded", "expense", expense.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            null, AuditJson.Of(new { expense.Number, expense.CategoryCode, amount = expense.Amount.Amount, paidFrom = expense.PaidFrom.ToString(),
                approvedBy = actor.ApprovedBy })), ct);
    }

    public async Task VoidAsync(VoidExpenseCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.ExpensesVoid, command.ApprovalId, cancellationToken);
        var expense = await expenses.GetAsync(command.ExpenseId, cancellationToken);
        if (expense is null || expense.TenantId != actor.TenantId || expense.BranchId != actor.BranchId)
        {
            throw new ValidationException("Expense not found.");
        }

        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            Rule(() =>
            {
                expense.Void(command.Reason, actor.UserId, now);
                return true;
            });
            await outbox.EnqueueAsync(ExpenseEvents.Voided, "expense", expense.Id,
                new { expense.Id, expense.Number, expense.VoidReason, expense.VoidedBy, expense.VoidedAt, actor.ApprovedBy }, ct);
            await auditLog.AppendAsync(new AuditEntry("expense.voided", "expense", expense.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
                null, AuditJson.Of(new { expense.Number, amount = expense.Amount.Amount, command.Reason, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
    }

    /// <summary>Expenses spent in the store-local period (voided ones listed but not counted) and drawer expenses without a category.</summary>
    public async Task<ExpenseList> ListAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.ExpensesRecord, null, cancellationToken);
        return await ListCoreAsync(actor, from, to, cancellationToken);
    }

    /// <summary>The expense list without a permission check (reports and the dashboard check their own).</summary>
    internal async Task<ExpenseList> ListCoreAsync(Actor actor, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (to < from)
        {
            throw new ValidationException("The end date is before the start date.");
        }

        var zone = await support.ZoneAsync(actor, cancellationToken);
        var rows = await expenses.ListAsync(actor.BranchId, from, to, cancellationToken);
        var outs = await cash.ListExpenseOutsAsync(actor.BranchId, StoreTime.Bounds(from, zone).From, StoreTime.Bounds(to, zone).To, cancellationToken);
        var linked = await expenses.ListLinkedMovementsAsync(outs.Select(m => m.Id).ToList(), cancellationToken);
        var loose = outs.Where(m => !linked.Contains(m.Id)).ToList();
        var names = await support.NamesAsync(rows.Select(r => r.UserId).Concat(loose.Select(m => m.UserId)), cancellationToken);
        var counted = rows.Where(r => r.Status == ExpenseStatus.Recorded).ToList();
        var byCategory = counted.GroupBy(r => r.CategoryCode)
            .Select(g => new ExpenseCategoryTotal(g.Key, g.First().CategoryName, g.Sum(r => r.Amount.Amount), g.Count()))
            .Concat(loose.Count == 0 ? [] : [new ExpenseCategoryTotal(ExpenseSettings.Uncategorised, "Uncategorised", -loose.Sum(m => m.Amount.Amount), loose.Count)])
            .OrderByDescending(c => c.Amount)
            .ToList();
        return new ExpenseList(
            rows.Select(r => new ExpenseRow(r.Id, r.Number, r.SpentOn, r.CategoryCode, r.CategoryName, r.Description, r.Amount.Amount,
                r.MethodName ?? (r.PaidFrom == ExpensePaidFrom.Drawer ? "Cash from drawer" : "Outside the drawer"), r.Reference, r.PhotoFile, r.Status,
                r.VoidReason, names[r.UserId])).ToList(),
            loose.Select(m => new UncategorisedExpense(m.Id, StoreTime.ToLocal(m.OccurredAt, zone), m.DocumentNumber, -m.Amount.Amount, m.Note,
                names[m.UserId])).ToList(),
            byCategory,
            byCategory.Sum(c => c.Amount));
    }

    public async Task<ExpenseSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return await settings.GetAsync(actor.TenantId, cancellationToken);
    }

    public async Task SaveSettingsAsync(SaveExpenseSettingsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SettingsEdit, command.ApprovalId, cancellationToken);
        Rule(() =>
        {
            command.Settings.Validate();
            return true;
        });
        var before = await settings.GetAsync(actor.TenantId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SaveAsync(actor.TenantId, command.Settings, actor.UserId, ct);
            await outbox.EnqueueAsync(ExpenseEvents.SettingsUpdated, "expense_settings", actor.TenantId, new { actor.TenantId, command.Settings }, ct);
            await auditLog.AppendAsync(new AuditEntry("settings.expenses_updated", "expense_settings", actor.TenantId, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, AuditJson.Of(before), AuditJson.Of(new { values = command.Settings, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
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
}
