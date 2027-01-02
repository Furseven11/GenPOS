using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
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

    /// <summary>UTC start and end of the local Monday-to-Sunday week that holds <paramref name="utc"/>.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) Week(DateTimeOffset utc, TimeZoneInfo zone)
    {
        var day = Day(utc, zone);
        var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        return (Bounds(monday, zone).From, Bounds(monday.AddDays(6), zone).To);
    }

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
public sealed partial class CheckoutHandler(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    Licensing.LicenceGate licences,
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
    ICustomerLedgerRepository customerLedgerRepository,
    ComplianceService compliance,
    IDiscountBeneficiaryRepository beneficiaries,
    Cash.CashDrawer drawer,
    Food.OpenOrderHandler openOrders,
    Gadgets.GadgetSales gadgets,
    ISelfOrderRepository selfOrders,
    LastPieceCheck lastPieces,
    IStoreOrderRepository storeOrders,
    StoreOrders.StoreOrderSignal storeOrderSignal,
    IManualInvoiceRepository manualInvoices,
    Cash.CashSupport cashSupport)
{
    public const string SalePrefix = "SAL";
    public const string VoidPrefix = "VOD";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CompleteSaleResult> CompleteAsync(CompleteSaleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        return await CompleteCoreAsync(actor, command, false, cancellationToken);
    }

    /// <summary>
    /// Completes a sale for an already authorised <paramref name="actor"/>. <paramref name="trustedPrices"/> skips the price,
    /// discount and credit rights check: only for sales the app builds itself (the e-services fee, whose amount comes from the
    /// fee table and is checked by the services handler). Runs inside the caller's unit of work when there is one.
    /// </summary>
    internal async Task<CompleteSaleResult> CompleteCoreAsync(Actor actor, CompleteSaleCommand command, bool trustedPrices,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await licences.EnsureCanSellAsync(cancellationToken);
        var priced = await pricer.PriceAsync(actor, command.Cart, cancellationToken);
        if (priced.Drafts.Count == 0)
        {
            throw new ValidationException("The cart is empty.");
        }

        Domain.Food.OpenOrder? openOrder = null;
        if (command.OpenOrderId is { } openOrderId)
        {
            openOrder = await openOrders.CheckPaymentAsync(actor, openOrderId, command.Cart, cancellationToken);
        }
        else if (command.Cart.Lines.Any(l => l.OrderLineId is not null))
        {
            throw new ValidationException("These items belong to an open order. Open the order to pay it.");
        }

        if (openOrder is null && !trustedPrices)
        {
            await EnsureModuleAsync(actor, command.Cart, cancellationToken);
        }

        var goods = await gadgets.PrepareAsync(actor, command, priced, cancellationToken);
        priced = goods.Priced;
        var fastOrder = command.Cart.FastFood ? await openOrders.PrepareFastAsync(actor, command.Cart, priced.Cart, command.TicketWidth, cancellationToken) : null;

        var tip = await TipAsync(actor, command, priced, cancellationToken);
        var tenders = Tenders(priced.Settings, goods.Tenders, tip);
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

        var last = LastPieceOutcome.None;
        if (!trustedPrices)
        {
            last = await lastPieces.BeforeSaleAsync(actor, priced.Drafts, priced.Places!, command.Cart.StoreOrderId, cancellationToken);
            if (last.Stops && !command.SellAnyway)
            {
                throw new LastPieceException(string.Join('\n', last.Notes.Where(n => n.Stops).Select(n => $"{n.Name}: {n.Text}")));
            }

            actor = await EnsurePriceRightsAsync(actor, priced, command.ApprovalId, credit, last.Stops, cancellationToken);
        }
        var customerName = string.IsNullOrWhiteSpace(command.Cart.CustomerName) ? customer?.Name : command.Cart.CustomerName;
        var special = priced.Special;
        if (special is not null && !priced.Cart.Lines.Any(l => l.HasSpecial))
        {
            throw new ValidationException($"No item in the cart gets the {special.Rule.Name} discount.");
        }

        var buyer = await BuyerAsync(command.Buyer, cancellationToken);
        var recipient = await RecipientAsync(command.DiscountRecipient, cancellationToken);
        var protectedPeople = new List<(string Id, string? Tin)>();
        foreach (var person in special?.People ?? [])
        {
            protectedPeople.Add((await compliance.ProtectAsync(person.IdText, cancellationToken),
                person.Tin is null ? null : await compliance.ProtectAsync(person.Tin, cancellationToken)));
        }

        var child = (Name: special?.ChildName is { } cn ? await compliance.ProtectAsync(cn, cancellationToken) : null,
            Birth: special?.ChildBirthDate is { } cb
                ? await compliance.ProtectAsync(cb.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), cancellationToken)
                : null);
        var now = clock.UtcNow;
        var registration = await compliance.RegistrationAsync(actor.DeviceId, now, cancellationToken);
        if (registration is null && await compliance.IsStoppedAsync(actor.DeviceId, cancellationToken))
        {
            throw new ValidationException("This counter's BIR registration was cancelled. Enter the new BIR details before selling again.");
        }

        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        Sale? sale = null;
        CustomerTransaction? charge = null;
        IReadOnlyList<Food.KitchenTicketPrint> kitchen = [];
        List<StockMovement> movements = [];
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, SalePrefix, ct);
            var invoiceNumber = await compliance.NextNumberAsync(actor, SeriesType.Invoice, ct);
            DiscountBeneficiary? beneficiary = null;
            var group = new List<GroupBeneficiary>();
            for (var i = 0; i < (special?.People.Count ?? 0); i++)
            {
                var person = special!.People[i];
                var (protectedId, protectedTin) = protectedPeople[i];
                var b = person.Existing;
                if (b is null)
                {
                    b = Rule(() => new DiscountBeneficiary(ids.NewId(), actor.TenantId, special.Rule.Code, person.Name, protectedId,
                        person.IdLookup, DiscountBeneficiary.Last4(person.NormalizedId), protectedTin, i == 0 ? customer?.Id : null, now, actor.UserId));
                    beneficiaries.Add(b);
                }
                else if (b.Name != person.Name || protectedTin is not null || (i == 0 && customer is not null && b.CustomerId != customer.Id))
                {
                    var existing = b;
                    Rule(() => existing.Update(person.Name, protectedId, DiscountBeneficiary.Last4(person.NormalizedId),
                        protectedTin ?? existing.TinProtected, i == 0 ? customer?.Id ?? existing.CustomerId : existing.CustomerId));
                }

                if (i == 0 && (child.Name is not null || child.Birth is not null))
                {
                    var parent = b;
                    Rule(() => parent.SetChild(child.Name ?? parent.ChildNameProtected, child.Birth ?? parent.ChildBirthProtected));
                }

                beneficiary ??= b;
                group.Add(new GroupBeneficiary(b.Id, person.Name));
            }

            var channel = priced.Channel is { } ch
                ? new SaleChannel(ch.Id, ch.Name, string.IsNullOrWhiteSpace(command.Cart.ChannelOrderId) ? null : command.Cart.ChannelOrderId.Trim(),
                    ch.CommissionPercent)
                : null;
            var (guests, server) = openOrder is null ? (0, (Guid?)null) : Food.OpenOrderHandler.Covers(openOrder);
            var order = fastOrder is null ? null : await openOrders.NextFastNumberAsync(actor, now, ct);
            var extras = new SaleExtras(invoiceNumber, special?.Request, beneficiary?.Id, special?.Name, buyer.Name, buyer.Address, buyer.TinProtected, recipient,
                command.Cart.OrderType, special is { IsGroup: true } ? group : null, channel, guests, server, order?.Code);
            var saleId = ids.NewId();
            sale = Rule(() => new Sale(saleId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number, command.Cart.PriceMode,
                customerName, priced.Drafts, priced.SaleDiscount, tenders, now, actor.ApprovedBy, customer?.Id, extras));
            sales.Add(sale);
            await gadgets.RecordSaleAsync(actor, goods, sale, now, ct);
            if (openOrder is not null)
            {
                await openOrders.ClosePaidAsync(actor, openOrder, command.Cart, sale, ct);
            }

            if (fastOrder is not null)
            {
                kitchen = await openOrders.AddFastAsync(actor, fastOrder, order!, sale, ct);
            }

            if (command.Cart.SelfOrderId is { } selfOrderId && await selfOrders.GetAsync(selfOrderId, ct) is { } own
                && own.TenantId == actor.TenantId && own.DeviceId == actor.DeviceId)
            {
                Rule(() => own.MarkPaid(saleId, actor.UserId, now));
            }

            if (command.Cart.StoreOrderId is { } storeOrderId && await storeOrders.GetAsync(storeOrderId, ct) is { } picked
                && picked.TenantId == actor.TenantId && picked.DeviceId == actor.DeviceId)
            {
                Rule(() => picked.MarkPaid(saleId, actor.UserId, now));
            }

            await compliance.AddTotalsAsync(actor, DocumentTypes.Sale, sale.Id, invoiceNumber, TotalsDelta.ForSale(sale), ct);
            drawer.Record(actor, shift, Domain.Cash.CashMovementKind.Sale, sale.Id, invoiceNumber,
                sale.Payments.Select(p => new Cash.DrawerLine(p.MethodCode, p.MethodName, priced.Settings.Method(p.MethodCode)?.IsCash == true,
                    p.Amount.Amount)), now);
            if (tip > 0)
            {
                drawer.RecordTip(actor, shift, sale.Id, invoiceNumber, tip, now);
            }

            if (sale.ChargedAmount > Money.Zero)
            {
                charge = await customerLedger.PostAsync(actor, customer!, CustomerTransactionType.Charge, sale.ChargedAmount,
                    new CustomerReference("sale", sale.Id, number), credit!.Issues.Count > 0 ? CustomerLedgerService.Describe(credit.Issues) : null,
                    null, credit.Issues.Count > 0 ? actor.ApprovedBy : null, ct);
            }

            movements = [];
            foreach (var line in sale.Lines.Where(l => l.TracksStock))
            {
                // Only from the stock of the service that sells it (docs/SPRINT-39.md).
                var place = priced.Places![line.ProductId];
                var balance = await stock.OpenAsync(ids, actor, line.ProductId, place, now, ct);
                var cost = balance.IssueOut(line.QuantityInBase, allowNegative: true, now);
                var movement = new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, line.ProductId, place,
                    StockMovementType.Sale, -line.QuantityInBase, line.UnitId, line.Quantity, cost, sale.Id, null, null, now, actor.ApprovedBy);
                stock.Add(movement);
                movements.Add(movement);
            }

            // Ingredients of the menu items' recipes (docs/SPRINT-12.md §5); like every sale, it goes through when the stock says none is left.
            foreach (var use in priced.Ingredients ?? [])
            {
                var balance = await stock.OpenAsync(ids, actor, use.ProductId, use.Place, now, ct);
                var cost = balance.IssueOut(use.Quantity, allowNegative: true, now);
                var movement = new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, use.ProductId, use.Place,
                    StockMovementType.Ingredient, -use.Quantity, use.BaseUnitId, use.Quantity, cost, sale.Id, null, null, now, actor.ApprovedBy);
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
                    invoice = invoiceNumber,
                    special = sale.SpecialDiscountType,
                    specialDiscount = sale.SpecialDiscounts.Amount,
                    beneficiaries = sale.Beneficiaries.Count == 0 ? (int?)null : sale.Beneficiaries.Count,
                    tip = tip > 0 ? tip : (decimal?)null,
                    openOrder = openOrder?.Label,
                    order = sale.OrderCode,
                    selfOrder = command.Cart.SelfOrderId,
                    storeOrder = command.Cart.StoreOrderId,
                    channel = sale.ChannelName,
                    channelOrder = sale.ChannelOrderId,
                    lastPiece = last.Notes.Count == 0 ? null : last.Notes.Select(n => new { n.ProductId, n.Text }),
                    approvedBy = actor.ApprovedBy,
                })), ct);
            var creditInfo = charge is not null && customer is not null
                ? new CreditReceiptInfo(customer.Code, customer.Name, charge.Amount.Amount, charge.BalanceAfter.Amount)
                : null;
            var receipt = await BuildReceiptAsync(actor, sale, PaperWidth.Mm80, false, ct, creditInfo, beneficiary, registration);
            await compliance.JournalAsync(actor, DocumentTypes.Sale, sale.Id, invoiceNumber, receipt, ct);
        }, cancellationToken);

        lastPieces.Sold(last, movements);
        if (command.Cart.StoreOrderId is not null)
        {
            storeOrderSignal.RaiseHolds();
        }

        var s = sale!;
        decimal? customerBalance = charge is not null ? charge.BalanceAfter.Amount
            : customer is not null ? (await customerLedger.BalanceAsync(actor.BranchId, customer.Id, cancellationToken)).Amount
            : null;
        return new CompleteSaleResult(s.Id, s.Number, s.Total.Amount, s.Tendered.Amount, s.Change.Amount,
            s.Payments.Any(p => priced.Settings.Method(p.MethodCode)?.IsCash == true), s.ChargedAmount.Amount, customerBalance, s.InvoiceNumber,
            s.OrderCode, kitchen);
    }

    /// <summary>New sales only of the kinds this store sells (docs/SPRINT-12.md §1). An open order can always be paid.</summary>
    private async Task EnsureModuleAsync(Actor actor, CartInput cart, CancellationToken ct)
    {
        var modules = await pricer.ModulesAsync(actor.TenantId, ct);
        var (on, name) = cart.OrderType == OrderType.None ? (modules.Sell, "Store selling")
            : cart.FastFood ? (modules.FastFood, "Fast food and café")
            : (modules.Food, "Carinderia");
        if (!on)
        {
            throw new ValidationException($"{name} is off for this branch. It can be turned on in App settings › What does this branch sell?");
        }
    }

    private async Task<DiscountRecipient?> RecipientAsync(DiscountRecipientInput? input, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(input?.Name) ? null : input.Name.Trim();
        var id = string.IsNullOrWhiteSpace(input?.IdNumber) ? null : input.IdNumber.Trim().ToUpperInvariant();
        if (name is null && id is null)
        {
            return null;
        }

        if (id is { Length: > 30 })
        {
            throw new ValidationException("The ID number is too long (30 characters at most).");
        }

        return new DiscountRecipient(name, id is null ? null : await compliance.ProtectAsync(id, ct),
            id is null ? null : DiscountBeneficiary.Last4(id));
    }

    private async Task<(string? Name, string? Address, string? TinProtected)> BuyerAsync(BuyerInput? buyer, CancellationToken ct)
    {
        if (buyer is null)
        {
            return (null, null, null);
        }

        var name = string.IsNullOrWhiteSpace(buyer.Name) ? null : buyer.Name.Trim();
        var address = string.IsNullOrWhiteSpace(buyer.Address) ? null : buyer.Address.Trim();
        var tin = string.IsNullOrWhiteSpace(buyer.Tin) ? null : ComplianceService.NormalizeTin(buyer.Tin, "Buyer TIN");
        if (name is null && (address is not null || tin is not null))
        {
            throw new ValidationException("Enter the buyer's registered name.");
        }

        return (name, address, tin is null ? null : await compliance.ProtectAsync(tin, ct));
    }

    public async Task<string> VoidAsync(VoidSaleCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await authorization.EnsureAsync(Permissions.SalesVoid, command.ApprovalId, cancellationToken);
        return await VoidCoreAsync(actor, command, cancellationToken);
    }

    /// <summary>Voids a sale for an already authorised actor (the e-services void voids its fee sale this way).</summary>
    internal async Task<string> VoidCoreAsync(Actor actor, VoidSaleCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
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
            throw new ValidationException("Only today's sales can be voided. Use Return items for older sales.");
        }

        if ((await sales.ListReturnsAsync(sale.Id, cancellationToken)).Count > 0)
        {
            throw new ValidationException("This sale has returns; it can't be voided. Return the rest of the items instead.");
        }

        if (await manualInvoices.ListForSalesAsync([sale.Id], cancellationToken) is { Count: > 0 } manual)
        {
            throw new ValidationException($"This sale was replaced by handwritten document {manual[0].ManualNumber}; it can't be voided.");
        }

        if (sale.DeviceId == actor.DeviceId && await cashSupport.IsInZAsync(actor, sale.Id, cancellationToken))
        {
            throw new ValidationException("This sale is already in a Z-reading. Use Return items instead.");
        }

        await gadgets.EnsureCanVoidAsync(actor, sale, cancellationToken);
        var movements = await stock.ListMovementsByDocumentAsync(sale.Id, cancellationToken);
        var header = await HeaderAsync(sale, cancellationToken);
        var approver = actor.ApprovedBy is { } a ? (await users.GetAsync(a, cancellationToken))?.DisplayName : null;
        var cashier = (await users.GetAsync(actor.UserId, cancellationToken))?.DisplayName ?? "?";
        var zone2 = StoreTime.Zone((await branches.GetAsync(sale.BranchId, cancellationToken))?.TimeZone);
        CustomerTransaction? charge = null;
        Customer? customer = null;
        if (sale.ChargedAmount > Money.Zero)
        {
            charge = await customerLedgerRepository.GetByReferenceAsync("sale", sale.Id, cancellationToken)
                     ?? throw new InvalidOperationException("The credit sale has no charge line.");
            customer = await customerLedger.LoadAsync(actor, charge.CustomerId, cancellationToken);
        }

        var shift = await drawer.ShiftAsync(actor, cancellationToken);
        var methodSettings = await pricer.SettingsAsync(actor.TenantId, cancellationToken);
        SaleVoid? saleVoid = null;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var number = await numberer.NextAsync(actor.BranchId, actor.DeviceId, VoidPrefix, ct);
            var seriesNumber = await compliance.NextNumberAsync(actor, SeriesType.Void, ct);
            saleVoid = Rule(() => new SaleVoid(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, number, sale.Id,
                sale.Number, command.Reason, now, actor.ApprovedBy, seriesNumber));
            Rule(() => sale.MarkVoided(saleVoid.Id));
            sales.Add(saleVoid);
            await openOrders.StopForSaleAsync(actor, sale, ct);
            await gadgets.RecordVoidAsync(actor, sale, number, now, ct);
            await compliance.AddTotalsAsync(actor, DocumentTypes.Void, saleVoid.Id, seriesNumber, TotalsDelta.ForVoid(sale), ct);
            drawer.Record(actor, shift, Domain.Cash.CashMovementKind.SaleVoid, saleVoid.Id, seriesNumber,
                sale.Payments.Select(p => new Cash.DrawerLine(p.MethodCode, p.MethodName, methodSettings.Method(p.MethodCode)?.IsCash == true,
                    -p.Amount.Amount)), now);
            await compliance.JournalAsync(actor, DocumentTypes.Void, saleVoid.Id, seriesNumber,
                ReceiptBuilder.BuildVoid(new VoidDocumentData(header, saleVoid, sale, cashier, approver, StoreTime.ToLocal(now, zone2)), PaperWidth.Mm80), ct);
            if (charge is not null)
            {
                await customerLedger.PostAsync(actor, customer!, CustomerTransactionType.ChargeReversal, -charge.Amount,
                    new CustomerReference("sale_void", saleVoid.Id, number), command.Reason, charge.Id, actor.ApprovedBy, ct);
            }

            var back = new List<StockMovement>();
            foreach (var m in movements.Where(m => m.ReversalOfId is null))
            {
                var balance = await stock.GetBalanceAsync(actor.BranchId, m.ProductId, m.Area, ct)
                              ?? throw new InvalidOperationException("Stock balance missing for a sold product.");
                var qty = new Quantity(-m.QuantityDelta.Value);
                balance.ReceiveIn(qty, m.UnitCost, now);
                var reversal = new StockMovement(ids.NewId(), actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId, m.ProductId, m.Area,
                    m.Type, qty, m.UnitId, m.QuantityEntered, m.UnitCost, saleVoid.Id, null, m.Id, now, actor.ApprovedBy);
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
                saleVoid.SeriesNumber,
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
        return saleVoid!.SeriesNumber ?? saleVoid.Number;
    }

    /// <summary>The void document of a voided sale (as issued, or marked REPRINT).</summary>
    public async Task<ReceiptDocument> GetVoidDocumentAsync(Guid saleId, PaperWidth width, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var sale = await LoadAsync(actor, saleId, cancellationToken);
        var saleVoid = await sales.GetVoidAsync(sale.Id, cancellationToken) ?? throw new ValidationException("This sale is not voided.");
        var zone = StoreTime.Zone((await branches.GetAsync(sale.BranchId, cancellationToken))?.TimeZone);
        var cashier = (await users.GetAsync(saleVoid.UserId, cancellationToken))?.DisplayName ?? "?";
        var approver = saleVoid.ApprovedBy is { } a ? (await users.GetAsync(a, cancellationToken))?.DisplayName : null;
        var header = await HeaderAsync(sale, cancellationToken, saleVoid.OccurredAt);
        return ReceiptBuilder.BuildVoid(new VoidDocumentData(header, saleVoid, sale, cashier, approver, StoreTime.ToLocal(saleVoid.OccurredAt, zone)),
            width);
    }

    internal async Task<DocumentHeader> HeaderAsync(Sale sale, CancellationToken ct, DateTimeOffset? at = null)
    {
        var branch = await branches.GetAsync(sale.BranchId, ct);
        var profile = await profiles.GetByTenantAsync(sale.TenantId, ct);
        var registration = await compliance.RegistrationAsync(sale.DeviceId, at ?? clock.UtcNow, ct);
        return new DocumentHeader(profile?.DisplayName ?? "Store", branch?.Name ?? string.Empty, branch?.Address, registration);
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
        var receipt = await BuildReceiptAsync(actor, sale, width, reprint: true, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await auditLog.AppendAsync(new AuditEntry("sale.reprinted", "sale", sale.Id, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, null, AuditJson.Of(new { sale = sale.Number, invoice = sale.InvoiceNumber, approvedBy = actor.ApprovedBy })), ct);
            await compliance.JournalAsync(actor, DocumentTypes.Reprint, sale.Id, sale.InvoiceNumber ?? sale.Number, receipt, ct);
        }, cancellationToken);
        return receipt;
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
            JsonSerializer.Serialize(command.Cart with { Special = null }, Json), now));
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
        return rows.Select(h => new HeldCartRow(h.Id, h.Label, h.CreatedAt, Deserialize(h).Lines.Count, people.GetValueOrDefault(h.UserId) ?? "?",
                Deserialize(h).FastFood))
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

    private async Task<Actor> EnsurePriceRightsAsync(Actor actor, PricingResult priced, Guid? approvalId, CreditCheck? credit, bool lastPiece, CancellationToken ct)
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

        if (lastPiece)
        {
            needed.Add(Permissions.SalesLastPiece);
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

        if (priced.Special is not null)
        {
            needed.Add(Permissions.SalesSpecialDiscount);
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

    /// <summary>Checks a cash tip (food service with tips switched on).</summary>
    private async Task<decimal> TipAsync(Actor actor, CompleteSaleCommand command, PricingResult priced, CancellationToken ct)
    {
        if (command.Tip == 0)
        {
            return 0m;
        }

        if (command.Tip < 0 || command.Tip != decimal.Round(command.Tip, 2) || command.Tip > 100_000m)
        {
            throw new ValidationException("Enter the tip in pesos and centavos.");
        }

        if (!(await pricer.FoodSettingsAsync(actor.TenantId, ct)).Tips || command.Cart.OrderType == OrderType.None)
        {
            throw new ValidationException("Tips are switched off (Food service settings).");
        }

        return command.Tip;
    }

    /// <summary>The payments; a cash tip is taken out of the first cash payment (the customer handed it over with the bill).</summary>
    private static IReadOnlyList<TenderDraft> Tenders(SalesSettings settings, IReadOnlyList<TenderInput> tenders, decimal tip = 0)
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

        if (tip > 0)
        {
            var cashIndex = result.FindIndex(t => t.IsCash);
            if (cashIndex < 0 || result[cashIndex].Given.Amount <= tip)
            {
                throw new ValidationException("A tip is taken in cash: enter the cash handed over, tip included.");
            }

            result[cashIndex] = result[cashIndex] with { Given = new Money(result[cashIndex].Given.Amount - tip) };
        }

        return result;
    }

    private async Task<ReceiptDocument> BuildReceiptAsync(Actor actor, Sale sale, PaperWidth width, bool reprint, CancellationToken ct,
        CreditReceiptInfo? credit = null, DiscountBeneficiary? beneficiary = null, TerminalRegistration? registration = null)
    {
        var branch = await branches.GetAsync(sale.BranchId, ct);
        var profile = await profiles.GetByTenantAsync(sale.TenantId, ct);
        var cashier = (await users.GetAsync(sale.UserId, ct))?.DisplayName ?? "?";
        var zone = StoreTime.Zone(branch?.TimeZone);
        var settings = await pricer.SettingsAsync(actor.TenantId, ct);
        var saleVoid = sale.Status == SaleStatus.Voided ? await sales.GetVoidAsync(sale.Id, ct) : null;
        if (credit is null && sale.ChargedAmount > Money.Zero && await customerLedgerRepository.GetByReferenceAsync("sale", sale.Id, ct) is { } charge
            && await customerLedger.LoadAsync(actor, charge.CustomerId, ct) is { } customer)
        {
            credit = new CreditReceiptInfo(customer.Code, customer.Name, charge.Amount.Amount, charge.BalanceAfter.Amount);
        }

        // The layout is the one in force when the sale was made: a sale from before registration stays unregistered.
        registration ??= await compliance.RegistrationAsync(sale.DeviceId, sale.OccurredAt, ct);
        SpecialReceiptInfo? special = null;
        var group = new List<SpecialReceiptInfo>();
        if (sale.SpecialDiscountType is { } type && sale.BeneficiaryId is { } bid)
        {
            beneficiary ??= await beneficiaries.GetAsync(bid, ct);
            var rule = (await compliance.SettingsAsync(sale.TenantId, ct)).Find(type);
            var idText = beneficiary is null
                ? "-"
                : registration is not null
                    ? await compliance.UnprotectOrNullAsync(beneficiary.IdNumberProtected, ct) ?? "-"
                    : beneficiary.MaskedId;
            var tin = registration is not null && beneficiary is not null ? await compliance.UnprotectOrNullAsync(beneficiary.TinProtected, ct) : null;
            special = new SpecialReceiptInfo(type, rule?.Name ?? type, rule?.IdLabel ?? "ID", sale.BeneficiaryName ?? beneficiary?.Name ?? "-", idText, tin);
            foreach (var member in sale.Beneficiaries)
            {
                var person = member.BeneficiaryId == bid && beneficiary is not null ? beneficiary : await beneficiaries.GetAsync(member.BeneficiaryId, ct);
                var memberId = person is null
                    ? "-"
                    : registration is not null
                        ? await compliance.UnprotectOrNullAsync(person.IdNumberProtected, ct) ?? "-"
                        : person.MaskedId;
                var memberTin = registration is not null && person is not null ? await compliance.UnprotectOrNullAsync(person.TinProtected, ct) : null;
                group.Add(new SpecialReceiptInfo(type, rule?.Name ?? type, rule?.IdLabel ?? "ID", member.Name, memberId, memberTin,
                    member.SpecialDiscount.Amount));
            }
        }

        var buyerTin = await compliance.UnprotectOrNullAsync(sale.BuyerTinProtected, ct);
        var data = new ReceiptData(profile?.DisplayName ?? "Store", branch?.Name ?? string.Empty, branch?.Address, sale, cashier,
            StoreTime.ToLocal(sale.OccurredAt, zone), settings.ReceiptFooter, saleVoid?.SeriesNumber ?? saleVoid?.Number,
            reprint ? StoreTime.ToLocal(clock.UtcNow, zone) : null, credit, registration, special, buyerTin, group.Count > 0 ? group : null);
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
        Area = m.Area.ToString(), // the service that sold it: the server must not guess (docs/SPRINT-39.md)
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
        s.InvoiceNumber,
        s.SpecialDiscountType,
        s.BeneficiaryId,
        SpecialSplit = s.SpecialSplit.ToString(),
        s.SpecialDiners,
        Beneficiaries = s.Beneficiaries.Select(b => new
        {
            b.Position,
            b.BeneficiaryId,
            b.Name,
            Gross = b.Gross.Amount,
            SpecialDiscount = b.SpecialDiscount.Amount,
            VatExemption = b.VatExemption.Amount,
            Net = b.Net.Amount,
        }),
        SpecialDiscounts = s.SpecialDiscounts.Amount,
        VatExemptions = s.VatExemptions.Amount,
        s.BuyerName,
        s.BuyerAddress,
        s.DiscountRecipientName,
        s.DiscountRecipientIdLast4,
        PriceMode = s.PriceMode.ToString(),
        OrderType = s.OrderType.ToString(),
        s.OrderCode,
        s.ChannelId,
        s.ChannelName,
        s.ChannelOrderId,
        s.ChannelCommissionPercent,
        ChannelCommission = s.ChannelCommission.Amount,
        s.GuestCount,
        s.ServerUserId,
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
            BundleSize = l.BundleSize?.Value,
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
            l.MealName,
            SpecialKind = l.SpecialKind?.ToString(),
            SpecialDiscount = l.SpecialDiscount.Amount,
            VatExemption = l.VatExemption.Amount,
            l.SpecialShare,
            l.Note,
            l.ParentLineNumber,
            Serials = l.SerialText is null ? null : l.Serials,
            l.SalespersonId,
            l.SalespersonName,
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
