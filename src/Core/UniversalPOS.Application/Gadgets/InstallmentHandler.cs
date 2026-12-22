using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using static UniversalPOS.Application.Catalog.CatalogGuard;

namespace UniversalPOS.Application.Gadgets;

public sealed record InstallmentStepView(Guid Id, InstallmentEntryType Type, DateTimeOffset LocalTime, string What, decimal Amount, decimal Fee, string? Detail,
    string? UserName, bool CanUndo);

public sealed record InstallmentRow(Guid Id, string Lender, string SaleNumber, string? CustomerName, int Months, string ApprovalCode, DateTimeOffset SoldLocal,
    int AgeDays, decimal Amount, decimal Balance, decimal Fees, IReadOnlyList<InstallmentStepView> Steps);

public sealed record LenderTotal(string Lender, int Sales, decimal Owed, int OldestDays);

public sealed record InstallmentList(IReadOnlyList<LenderTotal> Lenders, IReadOnlyList<InstallmentRow> Rows, decimal Owed);

/// <param name="Amount">What the lender settles of the sale, its fee included.</param>
public sealed record LenderPaidCommand(Guid InstallmentId, decimal Amount, decimal Fee, string? Reference, DateOnly? PaidOn, string? Note = null,
    Guid? ApprovalId = null);

/// <summary>
/// What banks and lenders still owe the store for installment sales (docs/SPRINT-14.md §5). The money comes to the store's
/// bank account, so nothing here touches the cash drawer.
/// </summary>
public sealed class InstallmentHandler(
    IAuthorizationService authorization,
    GadgetSupport support,
    GadgetSales sales,
    IGadgetRepository gadgets,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IIdGenerator ids)
{
    public async Task<InstallmentList> ListAsync(bool owedOnly = true, string? lender = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InstallmentsManage, null, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        var all = await gadgets.ListInstallmentsAsync(actor.BranchId, owedOnly, 1000, cancellationToken);
        var lenders = all.Where(i => i.Balance > Money.Zero).GroupBy(i => i.Lender, StringComparer.OrdinalIgnoreCase)
            .Select(g => new LenderTotal(g.Key, g.Count(), g.Sum(i => i.Balance.Amount), g.Max(i => Age(i, place)))).OrderByDescending(l => l.Owed).ToList();
        var rows = all.Where(i => lender is null || string.Equals(i.Lender, lender, StringComparison.OrdinalIgnoreCase)).Select(i => Row(i, place)).ToList();
        return new InstallmentList(lenders, rows, lenders.Sum(l => l.Owed));
    }

    public async Task RecordPaidAsync(LenderPaidCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.InstallmentsManage, command.ApprovalId, cancellationToken);
        var i = await LoadAsync(actor, command.InstallmentId, cancellationToken);
        var place = await support.PlaceAsync(actor, cancellationToken);
        if (command.PaidOn > place.Today)
        {
            throw new ValidationException("The date can't be in the future.");
        }

        await AddAsync(actor, i, InstallmentEntryType.Received, command.Amount, command.Fee, command.Reference, command.PaidOn ?? place.Today, null, command.Note,
            "installments.received", cancellationToken);
    }

    public async Task UndoAsync(Guid installmentId, Guid entryId, string reason, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationException("Enter the reason.");
        }

        var actor = await authorization.EnsureAsync(Permissions.InstallmentsManage, approvalId, cancellationToken);
        var i = await LoadAsync(actor, installmentId, cancellationToken);
        var entry = i.Entries.FirstOrDefault(e => e.Id == entryId) ?? throw new ValidationException("Payment not found.");
        await AddAsync(actor, i, InstallmentEntryType.Undone, entry.Amount.Amount, 0, null, null, entry.Id, reason, "installments.undone", cancellationToken);
    }

    private async Task AddAsync(Actor actor, Installment i, InstallmentEntryType type, decimal amount, decimal fee, string? reference, DateOnly? paidOn,
        Guid? undoes, string? note, string action, CancellationToken cancellationToken)
    {
        var name = await support.NameAsync(actor.UserId, cancellationToken);
        var entry = Rule(() => new InstallmentEntry(ids.NewId(), type, actor.DeviceId, actor.UserId, name,
            GadgetTime.After(support.Now, i.Entries.Select(e => e.OccurredAt)), new Money(amount), new Money(fee), reference, paidOn, undoes, note));
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await sales.AddAsync(i, entry, ct);
            await auditLog.AppendAsync(Audit(actor, action, "installment", i.Id, new { i.Lender, i.SaleNumber, amount, fee, reference, note,
                balance = i.Balance.Amount }), ct);
        }, cancellationToken);
    }

    private async Task<Installment> LoadAsync(Actor actor, Guid id, CancellationToken ct) =>
        await gadgets.GetInstallmentAsync(id, ct) is { } i && i.TenantId == actor.TenantId && i.BranchId == actor.BranchId
            ? i
            : throw new ValidationException("Installment not found.");

    private static int Age(Installment i, StorePlace place) => Math.Max(0, (int)(place.Now - i.SoldAt).TotalDays);

    private static InstallmentRow Row(Installment i, StorePlace place)
    {
        var undone = i.Entries.Select(e => e.Undoes).ToHashSet();
        return new InstallmentRow(i.Id, i.Lender, i.SaleNumber, i.CustomerName, i.Months, i.ApprovalCode, place.Local(i.SoldAt), Age(i, place), i.Amount.Amount,
            i.Balance.Amount, i.Fees.Amount, i.Entries.OrderByDescending(e => e.OccurredAt).Select(e => new InstallmentStepView(e.Id, e.Type, place.Local(e.OccurredAt),
                e.Type switch
                {
                    InstallmentEntryType.Received => "Lender paid",
                    InstallmentEntryType.Undone => "Payment taken back",
                    _ => "Owes less",
                }, e.Amount.Amount, e.Fee.Amount, string.Join(", ", new[] { e.PaidOn is { } d ? WarrantyDates.Day(d) : null, e.Reference, e.Note }
                    .Where(x => x is not null)), e.UserName, e.Type == InstallmentEntryType.Received && !undone.Contains(e.Id))).ToList());
    }
}
