using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

public sealed record ReturnableLine(int LineNumber, string Name, string UnitCode, decimal Sold, decimal Returned, decimal Left, decimal NetPerUnit,
    bool Returnable, bool TracksStock, int DecimalPlaces, IReadOnlyList<string>? Serials = null);

public sealed record RefundMethodChoice(string Code, string Name);

/// <param name="Blocked">Why no return can be taken (voided, outside the window, everything returned), else null.</param>
public sealed record ReturnPreview(Guid SaleId, string SaleNumber, string? SeriesNumber, DateTimeOffset OccurredAt, decimal Total,
    IReadOnlyList<ReturnableLine> Lines, IReadOnlyList<RefundMethodChoice> Methods, int WindowDays, string? Blocked,
    IReadOnlyList<ReturnRow> Returns);

public sealed record ReturnRow(Guid Id, string Number, DateTimeOffset OccurredAt, decimal Total, string Method, string Reason);

/// <param name="Restock">The item goes back on the shelf (false = damaged, no stock comes back).</param>
/// <param name="Serials">Which units come back (Sprint 14); not needed when all of them do.</param>
public sealed record ReturnLineInput(int LineNumber, decimal Quantity, bool Restock = true, IReadOnlyList<string>? Serials = null);

public sealed record ReturnSaleCommand(Guid SaleId, IReadOnlyList<ReturnLineInput> Lines, string RefundMethodCode, string Reason, Guid? ApprovalId = null);

public sealed record ReturnSaleResult(Guid ReturnId, string Number, decimal Refund, string RefundMethod, bool CashOut, decimal? CustomerBalance);

/// <summary>
/// Returns and refunds (Sprint 06): items taken back from a completed sale within the return window, with manager
/// approval. Writes the return document in the terminal's return series, stock back through the ledger (restocked
/// items only), the customer's ledger reversal for credit sales, the terminal totals, the e-journal, outbox and audit
/// in one unit of work. The original sale is never changed.
/// </summary>
public sealed class ReturnHandler(
    IAuthorizationService authorization,
    ISaleRepository sales,
    IStockRepository stock,
    IProductRepository products,
    IUnitRepository units,
    IUserRepository users,
    IBranchRepository branches,
    ISalesSettingsRepository salesSettings,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock,
    ComplianceService compliance,
    CheckoutHandler checkout,
    CustomerLedgerService customerLedger,
    ICustomerLedgerRepository customerLedgerRepository,
    Cash.CashDrawer drawer,
    Gadgets.GadgetSales gadgets)
{
    public const string ReturnPrefix = "RET";
    public const string ReturnCompleted = "sales.return.completed";

    public async Task<ReturnPreview> PreviewAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var sale = await LoadAsync(actor, saleId, cancellationToken);
        var returns = await sales.ListReturnsAsync(sale.Id, cancellationToken);
        var soFar = SoFar(returns);
        var window = (await compliance.SettingsAsync(actor.TenantId, cancellationToken)).ReturnWindowDays;
        var unitMap = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.DecimalPlaces);
        var withCustomer = await gadgets.WithCustomerAsync(actor, sale.Id, cancellationToken);
        var lines = sale.Lines.Select(l =>
        {
            var returned = soFar.TryGetValue(l.LineNumber, out var r) ? r.Quantity.Value : 0m;
            return new ReturnableLine(l.LineNumber, l.Name, l.UnitCode, l.Quantity.Value, returned, l.Quantity.Value - returned,
                l.Quantity.Value == 0 ? 0 : SaleMath.Centavos(l.Net.Amount / l.Quantity.Value), l.Returnable, l.TracksStock,
                unitMap.GetValueOrDefault(l.UnitId, 3), withCustomer[l.ProductId].Select(u => u.UnitSerial.Display).ToList());
        }).ToList();
        string? blocked = null;
        if (sale.Status != SaleStatus.Completed)
        {
            blocked = "This sale was voided.";
        }
        else if (clock.UtcNow - sale.OccurredAt > TimeSpan.FromDays(window))
        {
            blocked = $"Returns are taken within {window} days of the sale.";
        }
        else if (lines.All(l => l.Left <= 0 || !l.Returnable))
        {
            blocked = "Nothing left to return on this sale.";
        }

        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        return new ReturnPreview(sale.Id, sale.Number, sale.InvoiceNumber, StoreTime.ToLocal(sale.OccurredAt, zone), sale.Total.Amount, lines,
            await MethodsAsync(actor, sale, cancellationToken), window, blocked,
            returns.Select(r => new ReturnRow(r.Id, r.SeriesNumber ?? r.Number, StoreTime.ToLocal(r.OccurredAt, zone), r.Total.Amount, r.RefundMethodName,
                r.Reason)).ToList());
    }

    public async Task<ReturnSaleResult> ReturnAsync(ReturnSaleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SalesReturn, command.ApprovalId, cancellationToken);
        var sale = await LoadAsync(actor, command.SaleId, cancellationToken);
        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter the reason for the return.");
        }

        var chosen = command.Lines.Where(l => l.Quantity != 0).ToList();
        if (chosen.Count == 0)
        {
            throw new ValidationException("Enter the quantity to return.");
        }

        var methods = await MethodsAsync(actor, sale, cancellationToken);
        var method = methods.FirstOrDefault(m => string.Equals(m.Code, command.RefundMethodCode, StringComparison.OrdinalIgnoreCase))
                     ?? throw new ValidationException("Choose how the refund is given.");
        var returns = await sales.ListReturnsAsync(sale.Id, cancellationToken);
        var soFar = SoFar(returns);
        var window = (await compliance.SettingsAsync(actor.TenantId, cancellationToken)).ReturnWindowDays;
        var now = clock.UtcNow;
        var drafts = chosen.Select(l => new ReturnLineDraft(l.LineNumber, Rule(() => new Quantity(l.Quantity)), l.Restock)).ToList();

        // Check the domain rules before anything is numbered (a failed return uses no number).
        var check = Rule(() => new SaleReturn(ids.NewId(), actor.BranchId, actor.DeviceId, actor.UserId, "CHECK", null, sale, drafts, soFar,
            method.Code, method.Name, command.Reason, window, now, actor.ApprovedBy));
        CustomerTransaction? charge = null;
        Customer? customer = null;
        if (check.ToAccount)
        {
            charge = await customerLedgerRepository.GetByReferenceAsync("sale", sale.Id, cancellationToken)
                     ?? throw new InvalidOperationException("The credit sale has no charge line.");
            var refundedToAccount = returns.Where(r => r.ToAccount).Sum(r => r.Total.Amount);
            if (check.Total.Amount > charge.Amount.Amount - refundedToAccount)
            {
                throw new ValidationException(
                    $"Only ₱{charge.Amount.Amount - refundedToAccount:#,##0.00} of this sale was charged; refund the rest in cash.");
            }

            customer = await customerLedger.LoadAsync(actor, charge.CustomerId, cancellationToken);
        }

        var goods = await gadgets.PrepareReturnAsync(actor, sale, chosen, method.Code, check.Total.Amount, cancellationToken);
        var header = await checkout.HeaderAsync(sale, cancellationToken);
        var cashier = (await users.GetAsync(actor.UserId, cancellationToken))?.DisplayName ?? "?";
        var approver = actor.ApprovedBy is { } a ? (await users.GetAsync(a, cancellationToken))?.DisplayName : null;
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        var saleMovements = await stock.ListMovementsByDocumentAsync(sale.Id, cancellationToken);
        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        var refundIsCash = (await salesSettings.GetAsync(actor.TenantId, cancellationToken)).Method(method.Code)?.IsCash == true;
        SaleReturn? saleReturn = null;
        CustomerTransaction? reversal = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, ReturnPrefix, ct);
            var seriesNumber = await compliance.NextNumberAsync(actor, SeriesType.Return, ct);
            saleReturn = Rule(() => new SaleReturn(ids.NewId(), actor.BranchId, actor.DeviceId, actor.UserId, number, seriesNumber, sale, drafts, soFar,
                method.Code, method.Name, command.Reason, window, now, actor.ApprovedBy));
            sales.Add(saleReturn);
            drawer.Record(actor, shift, Domain.Cash.CashMovementKind.Return, saleReturn.Id, seriesNumber,
                [new Cash.DrawerLine(method.Code, method.Name, refundIsCash, -saleReturn.Total.Amount)], now);
            var back = new List<StockMovement>();
            foreach (var line in saleReturn.Lines.Where(l => l.Restock))
            {
                // Back into the service it was sold from, at the cost it left with (the sale's movement), else the line's snapshot cost.
                var sold = saleMovements.FirstOrDefault(m => m.ProductId == line.ProductId && m.ReversalOfId is null);
                var place = sold?.Area ?? ServiceRules.Home((await products.GetAsync(line.ProductId, ct))?.Areas ?? BusinessArea.Store);
                var balance = await stock.OpenAsync(ids, actor, line.ProductId, place, now, ct);
                var cost = sold?.UnitCost ?? line.UnitCost;
                balance.ReceiveIn(line.QuantityInBase, cost, now);
                var movement = new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, line.ProductId, place,
                    StockMovementType.Return, line.QuantityInBase, line.UnitId, line.Quantity, cost, saleReturn.Id, null, null, now, actor.ApprovedBy);
                stock.Add(movement);
                back.Add(movement);
            }

            if (charge is not null)
            {
                reversal = await customerLedger.PostAsync(actor, customer!, CustomerTransactionType.ChargeReversal, -saleReturn.Total,
                    new CustomerReference("sale_return", saleReturn.Id, number), command.Reason, charge.Id, actor.ApprovedBy, ct);
            }

            await gadgets.RecordReturnAsync(actor, goods, saleReturn, number, now, ct);
            await compliance.AddTotalsAsync(actor, DocumentTypes.Return, saleReturn.Id, seriesNumber, TotalsDelta.ForReturn(saleReturn), ct);
            await outbox.EnqueueAsync(ReturnCompleted, "sale_return", saleReturn.Id, Payload(saleReturn, back), ct);
            await auditLog.AppendAsync(new AuditEntry("sale.returned", "sale", sale.Id, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
                null, AuditJson.Of(new
                {
                    sale = sale.Number,
                    invoice = sale.InvoiceNumber,
                    returnNumber = seriesNumber,
                    refund = saleReturn.Total.Amount,
                    method = method.Code,
                    lines = saleReturn.Lines.Select(l => new { l.Sku, quantity = l.Quantity.Value, l.Restock }),
                    reason = command.Reason,
                    approvedBy = actor.ApprovedBy,
                })), ct);
            var document = ReceiptBuilder.BuildReturn(new ReturnDocumentData(header, saleReturn, cashier, approver, StoreTime.ToLocal(now, zone),
                reversal?.BalanceAfter.Amount), PaperWidth.Mm80);
            await compliance.JournalAsync(actor, DocumentTypes.Return, saleReturn.Id, seriesNumber, document, ct);
        }, cancellationToken);

        var settings = await salesSettings.GetAsync(actor.TenantId, cancellationToken);
        var r = saleReturn!;
        return new ReturnSaleResult(r.Id, r.SeriesNumber ?? r.Number, r.Total.Amount, r.RefundMethodName,
            settings.Method(r.RefundMethodCode)?.IsCash == true, reversal?.BalanceAfter.Amount);
    }

    /// <summary>The return document (as issued, or marked REPRINT).</summary>
    public async Task<ReceiptDocument> GetDocumentAsync(Guid returnId, PaperWidth width, bool reprint = false, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var r = await sales.GetReturnAsync(returnId, cancellationToken);
        if (r is null || r.TenantId != actor.TenantId || r.BranchId != actor.BranchId)
        {
            throw new ValidationException("Return not found.");
        }

        var sale = await LoadAsync(actor, r.SaleId, cancellationToken);
        var header = await checkout.HeaderAsync(sale, cancellationToken, r.OccurredAt);
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        var cashier = (await users.GetAsync(r.UserId, cancellationToken))?.DisplayName ?? "?";
        var approver = r.ApprovedBy is { } a ? (await users.GetAsync(a, cancellationToken))?.DisplayName : null;
        var document = ReceiptBuilder.BuildReturn(new ReturnDocumentData(header, r, cashier, approver, StoreTime.ToLocal(r.OccurredAt, zone), null,
            reprint ? StoreTime.ToLocal(clock.UtcNow, zone) : null), width);
        if (reprint)
        {
            await unitOfWork.ExecuteAsync(ct => compliance.JournalAsync(actor, DocumentTypes.Reprint, r.Id, r.SeriesNumber ?? r.Number, document, ct),
                cancellationToken);
        }

        return document;
    }

    /// <summary>Cash, the sale's own non-cash methods, or the customer's account for a credit sale.</summary>
    private async Task<IReadOnlyList<RefundMethodChoice>> MethodsAsync(Actor actor, Sale sale, CancellationToken ct)
    {
        var settings = await salesSettings.GetAsync(actor.TenantId, ct);
        var result = new List<RefundMethodChoice>();
        if (sale.ChargedAmount > Money.Zero)
        {
            result.Add(new RefundMethodChoice(PaymentMethodSetting.AccountCode, "Credit to customer's account"));
        }

        foreach (var m in settings.PaymentMethods.Where(m => m.Active && m.IsCash))
        {
            result.Add(new RefundMethodChoice(m.Code, m.Name));
        }

        foreach (var p in sale.Payments.Where(p => !p.IsAccount && p.MethodCode != PaymentMethodSetting.DepositCode && p.Amount > Money.Zero))
        {
            if (result.All(r => r.Code != p.MethodCode) && settings.Method(p.MethodCode) is { Active: true } m)
            {
                result.Add(new RefundMethodChoice(m.Code, m.Code == PaymentMethodSetting.InstallmentCode ? "Lender owes the store less" : m.Name));
            }
        }

        return result;
    }

    private static Dictionary<int, ReturnedSoFar> SoFar(IReadOnlyList<SaleReturn> returns) =>
        returns.SelectMany(r => r.Lines)
            .GroupBy(l => l.SaleLineNumber)
            .ToDictionary(g => g.Key, g => new ReturnedSoFar(new Quantity(g.Sum(l => l.Quantity.Value)), new Money(g.Sum(l => l.Amount.Amount)),
                new Money(g.Sum(l => l.Vat.Amount))));

    private async Task<Sale> LoadAsync(Actor actor, Guid saleId, CancellationToken ct)
    {
        var sale = await sales.GetAsync(saleId, ct);
        if (sale is null || sale.TenantId != actor.TenantId || sale.BranchId != actor.BranchId)
        {
            throw new ValidationException("Sale not found.");
        }

        return sale;
    }

    private static object Payload(SaleReturn r, IReadOnlyList<StockMovement> movements) => new
    {
        r.Id,
        r.TenantId,
        r.BranchId,
        r.DeviceId,
        r.UserId,
        r.Number,
        r.SeriesNumber,
        r.SaleId,
        r.SaleNumber,
        r.OriginalInvoiceNumber,
        r.CustomerId,
        r.RefundMethodCode,
        r.Reason,
        r.OccurredAt,
        r.ApprovedBy,
        Total = r.Total.Amount,
        Vat = r.VatAmount.Amount,
        Lines = r.Lines.Select(l => new
        {
            l.LineNumber,
            l.SaleLineNumber,
            l.ProductId,
            l.Sku,
            l.UnitId,
            Quantity = l.Quantity.Value,
            QuantityInBase = l.QuantityInBase.Value,
            l.Restock,
            Amount = l.Amount.Amount,
            Vat = l.Vat.Amount,
            CostAmount = l.CostAmount.Amount,
        }),
        Movements = movements.Select(m => new
        {
            m.Id,
            m.ProductId,
            Area = m.Area.ToString(),
            Type = m.Type.ToString(),
            QuantityDelta = m.QuantityDelta.Value,
            m.UnitId,
            UnitCost = m.UnitCost.Amount,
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
}
