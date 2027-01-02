using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Compliance;

/// <param name="ManualNumber">The number on the handwritten booklet.</param>
public sealed record RecordManualInvoiceCommand(Guid SaleId, string ManualNumber, DateOnly ManualDate, string Reason, Guid? ApprovalId = null);

public sealed record ManualInvoiceView(string ManualNumber, DateOnly ManualDate, decimal Amount, string Reason);

/// <summary>
/// A buyer who needs a handwritten invoice returns the printed one (RR 16-2018). The cashier writes the booklet, and this
/// records which number replaced the sale, so the BIR summary can deduct it. Needs sales.void (or a manager's approval).
/// </summary>
public sealed class ManualInvoiceHandler(
    IAuthorizationService authorization,
    ISaleRepository sales,
    IManualInvoiceRepository manuals,
    IBranchRepository branches,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    public async Task<ManualInvoiceView?> GetAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        authorization.RequireSignedIn();
        return (await manuals.ListForSalesAsync([saleId], cancellationToken)).Select(View).FirstOrDefault();
    }

    public async Task<ManualInvoiceView> RecordAsync(RecordManualInvoiceCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SalesVoid, command.ApprovalId, cancellationToken);
        var sale = await sales.GetAsync(command.SaleId, cancellationToken);
        if (sale is null || sale.TenantId != actor.TenantId || sale.BranchId != actor.BranchId)
        {
            throw new ValidationException("Sale not found.");
        }

        if (sale.DeviceId != actor.DeviceId)
        {
            throw new ValidationException("Record it on the counter that made the sale.");
        }

        if (sale.Status != SaleStatus.Completed)
        {
            throw new ValidationException("This sale is voided; there is nothing to replace.");
        }

        if ((await sales.ListReturnsAsync(sale.Id, cancellationToken)).Count > 0)
        {
            throw new ValidationException("This sale has returns, so it can't be replaced by a handwritten document.");
        }

        if ((await manuals.ListForSalesAsync([sale.Id], cancellationToken)).FirstOrDefault() is { } before)
        {
            throw new ValidationException($"This sale was already replaced by handwritten document {before.ManualNumber}.");
        }

        var number = command.ManualNumber?.Trim() ?? string.Empty;
        if (number.Length > 0 && await manuals.NumberUsedAsync(actor.TenantId, number, cancellationToken))
        {
            throw new ValidationException($"Handwritten document {number} is already recorded for another sale.");
        }

        var now = clock.UtcNow;
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        if (command.ManualDate > StoreTime.Day(now, zone) || command.ManualDate < StoreTime.Day(sale.OccurredAt, zone))
        {
            throw new ValidationException("The handwritten document's date must be from the day of the sale until today.");
        }

        ManualInvoice record;
        try
        {
            record = new ManualInvoice(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, sale.Id, sale.Number, sale.InvoiceNumber, number,
                command.ManualDate, sale.Total, sale.VatAmount, command.Reason, actor.UserId, actor.ApprovedBy, now);
        }
        catch (DomainException ex)
        {
            throw new ValidationException(ex.Message, ex);
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            manuals.Add(record);
            await outbox.EnqueueAsync(ComplianceEvents.ManualInvoiceRecorded, "manual_invoice", record.Id, new
            {
                record.Id,
                record.TenantId,
                record.BranchId,
                record.DeviceId,
                record.SaleId,
                record.SaleNumber,
                record.OriginalNumber,
                record.ManualNumber,
                record.ManualDate,
                Amount = record.Amount.Amount,
                VatAmount = record.VatAmount.Amount,
                record.Reason,
                record.UserId,
                record.ApprovedBy,
                record.OccurredAt,
            }, ct);
            await auditLog.AppendAsync(new AuditEntry("sale.manual_invoice_recorded", "sale", sale.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { sale = sale.Number, invoice = sale.InvoiceNumber, manual = number, date = command.ManualDate,
                    amount = sale.Total.Amount, reason = record.Reason, approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return View(record);
    }

    private static ManualInvoiceView View(ManualInvoice m) => new(m.ManualNumber, m.ManualDate, m.Amount.Amount, m.Reason);
}
