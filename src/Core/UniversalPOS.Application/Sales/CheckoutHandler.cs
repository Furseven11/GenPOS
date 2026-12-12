using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>The store's local time (the branch's time zone; the device's zone if the id is unknown).</summary>
internal static class StoreTime
{
    public static TimeZoneInfo Zone(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
        {
            return zone;
        }

        return TimeZoneInfo.Local;
    }

    public static DateTimeOffset ToLocal(DateTimeOffset utc, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(utc, zone);

    public static DateOnly Day(DateTimeOffset utc, TimeZoneInfo zone) => DateOnly.FromDateTime(ToLocal(utc, zone).DateTime);

    /// <summary>UTC start and end of a local day.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Bounds(DateOnly day, TimeZoneInfo zone)
    {
        var start = day.ToDateTime(TimeOnly.MinValue);
        var from = new DateTimeOffset(start, zone.GetUtcOffset(start)).ToUniversalTime();
        var next = start.AddDays(1);
        var to = new DateTimeOffset(next, zone.GetUtcOffset(next)).ToUniversalTime();
        return (from, to);
    }
}

/// <summary>
/// Completes, voids and reprints sales; holds and resumes carts. A completed sale is written with its stock movements,
/// outbox event and audit entry in one unit of work, and is never changed afterwards.
/// </summary>
public sealed class CheckoutHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    CartPricer pricer,
    ISaleRepository sales,
    IHeldCartRepository heldCarts,
    IStockRepository stock,
    IUserRepository users,
    IBranchRepository branches,
    IBusinessProfileRepository profiles,
    IDocumentNumberer numberer,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock,
    CustomerLedgerService customerLedger,
    ICustomerLedgerRepository customerLedgerRepository)
{
    public const string SalePrefix = "SAL";
    public const string VoidPrefix = "VOD";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CompleteSaleResult> CompleteAsync(CompleteSaleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var priced = await pricer.PriceAsync(actor, command.Cart, cancellationToken);
        if (priced.Drafts.Count == 0)
        {
            throw new ValidationException("The cart is empty.");
        }

        var tenders = Tenders(priced.Settings, command.Tenders);
        var charged = new Money(tenders.Where(t => t.MethodCode == PaymentMethodSetting.AccountCode).Sum(t => t.Given.Amount));
        var customerId = command.Cart.CustomerId is { } cid && cid != Guid.Empty ? cid : (Guid?)null;
        CreditCheck? credit = null;
        Customer? customer = null;
        if (charged > Money.Zero)
        {
            if (customerId is null)
            {
                throw new ValidationException("Choose the customer to charge.");
            }

            credit = await customerLedger.CheckAsync(actor, customerId.Value, charged, cancellationToken);
            customer = credit.Customer;
        }
        else if (customerId is not null)
        {
            customer = await customerLedger.LoadAsync(actor, customerId.Value, cancellationToken);
        }

        actor = await EnsurePriceRightsAsync(actor, priced, command.ApprovalId, credit, cancellationToken);
        var customerName = string.IsNullOrWhiteSpace(command.Cart.CustomerName) ? customer?.Name : command.Cart.CustomerName;
        var now = clock.UtcNow;
        Sale? sale = null;
        CustomerTransaction? charge = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, SalePrefix, ct);
            var saleId = ids.NewId();
            sale = Rule(() => new Sale(saleId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number, command.Cart.PriceMode,
                customerName, priced.Drafts, priced.SaleDiscount, tenders, now, actor.ApprovedBy, customer?.Id));
            sales.Add(sale);
            if (sale.ChargedAmount > Money.Zero)
            {
                charge = await customerLedger.PostAsync(actor, customer!, CustomerTransactionType.Charge, sale.ChargedAmount,
                    new CustomerReference("sale", sale.Id, number), credit!.Issues.Count > 0 ? CustomerLedgerService.Describe(credit.Issues) : null,
                    null, credit.Issues.Count > 0 ? actor.ApprovedBy : null, ct);
            }

            var movements = new List<StockMovement>();
            foreach (var line in sale.Lines.Where(l => l.TracksStock))
            {
                var balance = await stock.GetBalanceAsync(actor.BranchId, line.ProductId, ct);
                if (balance is null)
                {
                    balance = new StockBalance(ids.NewId(), actor.TenantId, actor.BranchId, line.ProductId, now);
                    stock.Add(balance);
                }

                var cost = balance.IssueOut(line.QuantityInBase, allowNegative: true, now);
                var movement = new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, line.ProductId,
                    StockMovementType.Sale, -line.QuantityInBase, line.UnitId, line.Quantity, cost, sale.Id, null, null, now, actor.ApprovedBy);
                stock.Add(movement);
                movements.Add(movement);
            }

            await outbox.EnqueueAsync(SalesEvents.SaleCompleted, "sale", sale.Id, Payload(sale, movements), ct);
            await auditLog.AppendAsync(new AuditEntry("sale.completed", "sale", sale.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new
                {
                    number,
                    total = sale.Total.Amount,
                    lines = sale.Lines.Count,
                    discounts = sale.LineDiscounts.Amount + sale.SaleDiscount.Amount,
                    overrides = sale.Lines.Where(l => l.PriceSource == LinePriceSource.Override)
                        .Select(l => new { l.Sku, oldPrice = l.ListPrice.Amount, newPrice = l.UnitPrice.Amount }),
                    priceMode = sale.PriceMode.ToString(),
                    payments = sale.Payments.Select(p => new { p.MethodCode, amount = p.Amount.Amount }),
                    customer = customer?.Code,
                    charged = sale.ChargedAmount.Amount,
                    approvedBy = actor.ApprovedBy,
                })), ct);
        }, cancellationToken);

        var s = sale!;
        decimal? customerBalance = charge is not null ? charge.BalanceAfter.Amount
            : customer is not null ? (await customerLedger.BalanceAsync(actor.BranchId, customer.Id, cancellationToken)).Amount
            : null;
        return new CompleteSaleResult(s.Id, s.Number, s.Total.Amount, s.Tendered.Amount, s.Change.Amount,
            s.Payments.Any(p => priced.Settings.Method(p.MethodCode)?.IsCash == true), s.ChargedAmount.Amount, customerBalance);
    }

    public async Task<string> VoidAsync(VoidSaleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SalesVoid, command.ApprovalId, cancellationToken);
        var sale = await LoadAsync(actor, command.SaleId, cancellationToken);
        if (sale.Status != SaleStatus.Completed)
        {
            throw new ValidationException("This sale is already voided.");
        }

        if (string.IsNullOrWhiteSpace(command.Reason))
        {
            throw new ValidationException("Enter the reason for the void.");
        }

        var now = clock.UtcNow;
        var zone = await ZoneAsync(actor, cancellationToken);
        if (StoreTime.Day(sale.OccurredAt, zone) != StoreTime.Day(now, zone))
        {
            throw new ValidationException("Only today's sales can be voided. Returns and refunds come in a later update.");
        }

        var movements = await stock.ListMovementsByDocumentAsync(sale.Id, cancellationToken);
        CustomerTransaction? charge = null;
        Customer? customer = null;
        if (sale.ChargedAmount > Money.Zero)
        {
            charge = await customerLedgerRepository.GetByReferenceAsync("sale", sale.Id, cancellationToken)
                     ?? throw new InvalidOperationException("The credit sale has no charge line.");
            customer = await customerLedger.LoadAsync(actor, charge.CustomerId, cancellationToken);
        }

        SaleVoid? saleVoid = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, VoidPrefix, ct);
            saleVoid = Rule(() => new SaleVoid(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number, sale.Id,
                sale.Number, command.Reason, now, actor.ApprovedBy));
            Rule(() => sale.MarkVoided(saleVoid.Id));
            sales.Add(saleVoid);
            if (charge is not null)
            {
                await customerLedger.PostAsync(actor, customer!, CustomerTransactionType.ChargeReversal, -charge.Amount,
                    new CustomerReference("sale_void", saleVoid.Id, number), command.Reason, charge.Id, actor.ApprovedBy, ct);
            }

            var back = new List<StockMovement>();
            foreach (var m in movements.Where(m => m.ReversalOfId is null))
            {
                var balance = await stock.GetBalanceAsync(actor.BranchId, m.ProductId, ct)
                              ?? throw new InvalidOperationException("Stock balance missing for a sold product.");
                var qty = new Quantity(-m.QuantityDelta.Value);
                balance.ReceiveIn(qty, m.UnitCost, now);
                var reversal = new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, m.ProductId,
                    StockMovementType.Sale, qty, m.UnitId, m.QuantityEntered, m.UnitCost, saleVoid.Id, null, m.Id, now, actor.ApprovedBy);
                stock.Add(reversal);
                back.Add(reversal);
            }

            await outbox.EnqueueAsync(SalesEvents.SaleVoided, "sale_void", saleVoid.Id, new
            {
                saleVoid.Id,
                saleVoid.TenantId,
                saleVoid.BranchId,
                saleVoid.DeviceId,
                saleVoid.UserId,
                saleVoid.Number,
                saleVoid.SaleId,
                saleVoid.SaleNumber,
                saleVoid.Reason,
                saleVoid.OccurredAt,
                saleVoid.ApprovedBy,
                Movements = back.Select(MovementPayload),
            }, ct);
            await auditLog.AppendAsync(new AuditEntry("sale.voided", "sale", sale.Id, actor.TenantId, actor.BranchId, actor.DeviceId,
                actor.UserId, null, AuditJson.Of(new { sale = sale.Number, voidNumber = number, total = sale.Total.Amount, reason = command.Reason,
                    approvedBy = actor.ApprovedBy })), ct);
        }, cancellationToken);
        return saleVoid!.Number;
    }

    /// <summary>The receipt of a completed sale, as first printed (any user who may see the sale).</summary>
    public async Task<ReceiptDocument> GetReceiptAsync(Guid saleId, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var sale = await LoadAsync(actor, saleId, cancellationToken);
        return await BuildReceiptAsync(actor, sale, width, reprint: false, cancellationToken);
    }

    /// <summary>A reprint: needs sales.reprint (or approval), is marked REPRINT with the time, and is audited.</summary>
    public async Task<ReceiptDocument> ReprintAsync(Guid saleId, PaperWidth width, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesReprint, approvalId, cancellationToken);
        var sale = await LoadAsync(actor, saleId, cancellationToken);
        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(new AuditEntry("sale.reprinted", "sale", sale.Id, actor.TenantId, actor.BranchId,
            actor.DeviceId, actor.UserId, null, AuditJson.Of(new { sale = sale.Number, approvedBy = actor.ApprovedBy })), ct), cancellationToken);
        return await BuildReceiptAsync(actor, sale, width, reprint: true, cancellationToken);
    }

    public async Task<Guid> HoldAsync(HoldCartCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        if (command.Cart.Lines.Count == 0)
        {
            throw new ValidationException("The cart is empty.");
        }

        var now = clock.UtcNow;
        var zone = await ZoneAsync(actor, cancellationToken);
        var label = string.IsNullOrWhiteSpace(command.Label)
            ? command.Cart.CustomerName ?? $"Cart {StoreTime.ToLocal(now, zone).ToString("HH:mm", CultureInfo.InvariantCulture)}"
            : command.Label.Trim();
        var held = Rule(() => new HeldCart(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, label,
            JsonSerializer.Serialize(command.Cart, Json), now));
        await unitOfWork.ExecuteAsync(_ =>
        {
            heldCarts.Add(held);
            return Task.CompletedTask;
        }, cancellationToken);
        return held.Id;
    }

    public async Task<IReadOnlyList<HeldCartRow>> ListHeldAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var rows = await heldCarts.ListAsync(actor.DeviceId, cancellationToken);
        var people = (await users.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.DisplayName);
        return rows.Select(h => new HeldCartRow(h.Id, h.Label, h.CreatedAt, Deserialize(h).Lines.Count, people.GetValueOrDefault(h.UserId) ?? "?"))
            .ToList();
    }

    /// <summary>Takes the held cart back into the till (it is removed from the held list).</summary>
    public async Task<CartInput> ResumeAsync(Guid heldCartId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var held = await heldCarts.GetAsync(heldCartId, cancellationToken);
        if (held is null || held.DeviceId != actor.DeviceId || held.TenantId != actor.TenantId)
        {
            throw new ValidationException("Held cart not found.");
        }

        var cart = Deserialize(held);
        await unitOfWork.ExecuteAsync(_ =>
        {
            heldCarts.Remove(held);
            return Task.CompletedTask;
        }, cancellationToken);
        return cart;
    }

    private async Task<Actor> EnsurePriceRightsAsync(Actor actor, PricingResult priced, Guid? approvalId, CreditCheck? credit, CancellationToken ct)
    {
        var needed = new List<string>();
        if (credit is not null)
        {
            // Strongest first: a charge with a credit issue needs the over-limit right, and any charge needs the charge right.
            if (credit.Issues.Count > 0)
            {
                needed.Add(Permissions.CustomersCreditOverLimit);
            }

            needed.Add(Permissions.CustomersCharge);
        }

        if (priced.Cart.HasOverride)
        {
            needed.Add(Permissions.SalesPriceOverride);
        }

        if (priced.Cart.MaxDiscountPercent > priced.Settings.DiscountLimitPercent)
        {
            needed.Add(Permissions.SalesDiscountOverLimit);
        }

        if (priced.Cart.LineDiscounts + priced.Cart.SaleDiscount > 0)
        {
            needed.Add(Permissions.SalesDiscount);
        }

        if (needed.Count == 0)
        {
            return actor;
        }

        var mine = await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, ct);
        var missing = needed.Where(p => !mine.Has(p)).ToList();
        if (missing.Count == 0)
        {
            return actor;
        }

        // One approval covers the sale: it is asked for the strongest missing right, and the approving manager must
        // also hold the others.
        var approved = await authorization.EnsureAsync(missing[0], approvalId, ct);
        if (approved.ApprovedBy is { } approver && missing.Count > 1)
        {
            var theirs = await permissionResolver.ResolveAsync(approver, actor.BranchId, ct);
            var lacking = missing.Skip(1).FirstOrDefault(p => !theirs.Has(p));
            if (lacking is not null)
            {
                throw new ForbiddenException(lacking, "The approving manager may not give this discount, price or credit.");
            }
        }

        return approved;
    }

    private static IReadOnlyList<TenderDraft> Tenders(SalesSettings settings, IReadOnlyList<TenderInput> tenders)
    {
        ArgumentNullException.ThrowIfNull(tenders);
        var result = new List<TenderDraft>();
        foreach (var t in tenders.Where(t => t.Amount != 0))
        {
            var method = settings.Method(t.MethodCode);
            if (method is null || !method.Active)
            {
                throw new ValidationException($"Unknown payment method {t.MethodCode}.");
            }

            if (t.Amount < 0)
            {
                throw new ValidationException("A payment can't be negative.");
            }

            var reference = string.IsNullOrWhiteSpace(t.Reference) ? null : t.Reference.Trim();
            if (method.RequiresReference && reference is null)
            {
                throw new ValidationException($"Enter the {method.Name} reference number.");
            }

            result.Add(new TenderDraft(method.Code, method.Name, method.IsCash, new Money(t.Amount), reference));
        }

        if (result.Count == 0)
        {
            throw new ValidationException("Enter the payment.");
        }

        return result;
    }

    private async Task<ReceiptDocument> BuildReceiptAsync(Actor actor, Sale sale, PaperWidth width, bool reprint, CancellationToken ct)
    {
        var branch = await branches.GetAsync(sale.BranchId, ct);
        var profile = await profiles.GetByTenantAsync(sale.TenantId, ct);
        var cashier = (await users.GetAsync(sale.UserId, ct))?.DisplayName ?? "?";
        var zone = StoreTime.Zone(branch?.TimeZone);
        var settings = await pricer.SettingsAsync(actor.TenantId, ct);
        var saleVoid = sale.Status == SaleStatus.Voided ? await sales.GetVoidAsync(sale.Id, ct) : null;
        CreditReceiptInfo? credit = null;
        if (sale.ChargedAmount > Money.Zero && await customerLedgerRepository.GetByReferenceAsync("sale", sale.Id, ct) is { } charge
            && await customerLedger.LoadAsync(actor, charge.CustomerId, ct) is { } customer)
        {
            credit = new CreditReceiptInfo(customer.Code, customer.Name, charge.Amount.Amount, charge.BalanceAfter.Amount);
        }

        var data = new ReceiptData(profile?.DisplayName ?? "Store", branch?.Name ?? string.Empty, branch?.Address, sale, cashier,
            StoreTime.ToLocal(sale.OccurredAt, zone), settings.ReceiptFooter, saleVoid?.Number,
            reprint ? StoreTime.ToLocal(clock.UtcNow, zone) : null, credit);
        return ReceiptBuilder.Build(data, width);
    }

    private async Task<Sale> LoadAsync(Actor actor, Guid saleId, CancellationToken ct)
    {
        var sale = await sales.GetAsync(saleId, ct);
        if (sale is null || sale.TenantId != actor.TenantId || sale.BranchId != actor.BranchId)
        {
            throw new ValidationException("Sale not found.");
        }

        return sale;
    }

    private async Task<TimeZoneInfo> ZoneAsync(Actor actor, CancellationToken ct) =>
        StoreTime.Zone((await branches.GetAsync(actor.BranchId, ct))?.TimeZone);

    private static CartInput Deserialize(HeldCart held) =>
        JsonSerializer.Deserialize<CartInput>(held.CartJson, Json) ?? CartInput.Empty;

    private static object MovementPayload(StockMovement m) => new
    {
        m.Id,
        m.ProductId,
        Type = m.Type.ToString(),
        QuantityDelta = m.QuantityDelta.Value,
        m.UnitId,
        QuantityEntered = m.QuantityEntered.Value,
        UnitCost = m.UnitCost.Amount,
        m.ReversalOfId,
        m.OccurredAt,
    };

    private static object Payload(Sale s, IReadOnlyList<StockMovement> movements) => new
    {
        s.Id,
        s.TenantId,
        s.BranchId,
        s.DeviceId,
        s.UserId,
        s.Number,
        PriceMode = s.PriceMode.ToString(),
        s.CustomerName,
        s.CustomerId,
        Charged = s.ChargedAmount.Amount,
        s.OccurredAt,
        s.ApprovedBy,
        Gross = s.GrossTotal.Amount,
        LineDiscounts = s.LineDiscounts.Amount,
        SaleDiscount = s.SaleDiscount.Amount,
        Total = s.Total.Amount,
        VatableSales = s.VatableSales.Amount,
        Vat = s.VatAmount.Amount,
        VatExemptSales = s.VatExemptSales.Amount,
        ZeroRatedSales = s.ZeroRatedSales.Amount,
        Tendered = s.Tendered.Amount,
        Change = s.Change.Amount,
        Lines = s.Lines.Select(l => new
        {
            l.LineNumber,
            l.ProductId,
            l.Sku,
            l.Name,
            l.UnitId,
            l.UnitCode,
            Quantity = l.Quantity.Value,
            QuantityInBase = l.QuantityInBase.Value,
            UnitPrice = l.UnitPrice.Amount,
            ListPrice = l.ListPrice.Amount,
            PriceSource = l.PriceSource.ToString(),
            Gross = l.Gross.Amount,
            LineDiscount = l.LineDiscount.Amount,
            SaleDiscountShare = l.SaleDiscountShare.Amount,
            Net = l.Net.Amount,
            l.TaxCategoryId,
            TaxKind = l.TaxKind.ToString(),
            l.TaxRate,
            Vat = l.VatAmount.Amount,
            UnitCost = l.UnitCost.Amount,
            CostAmount = l.CostAmount.Amount,
        }),
        Payments = s.Payments.Select(p => new
        {
            p.LineNumber,
            p.MethodCode,
            p.MethodName,
            Amount = p.Amount.Amount,
            Tendered = p.Tendered.Amount,
            Change = p.Change.Amount,
            p.Reference,
        }),
        Movements = movements.Select(MovementPayload),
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
