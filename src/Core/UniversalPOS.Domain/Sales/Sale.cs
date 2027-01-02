using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Domain.Sales;

public enum SaleStatus
{
    Completed = 1,
    Voided = 2,
}

/// <summary>How the customer takes the food (Sprint 08e). <see cref="None"/> = an ordinary store sale.</summary>
public enum OrderType
{
    None = 0,
    DineIn = 1,
    TakeOut = 2,
    Delivery = 3,
}

/// <summary>A line as the till built it, before the sale computes totals, discounts shares and VAT.</summary>
/// <param name="UnitPrice">VAT-inclusive price of one <paramref name="UnitId"/>.</param>
/// <param name="ListPrice">The retail price before a break, wholesale or override.</param>
/// <param name="UnitCost">Average cost of one base unit at the time of sale (cost of goods sold).</param>
/// <param name="ScPwdQualified">Product flag (Sprint 06): the item gets the SC/PWD main rate.</param>
/// <param name="Bnpc">Product flag (Sprint 06): basic necessity / prime commodity.</param>
/// <param name="Returnable">Product flag (Sprint 06): the item can be taken back.</param>
/// <param name="Note">Kitchen/customer note on the item, e.g. "walang sibuyas" or "Spicy" (Sprint 08e).</param>
/// <param name="ParentLineNumber">For an add-on or set-meal choice: the line number of the item it belongs to.</param>
/// <param name="Picks">Group SC/PWD by picked items (Sprint 08e Step 3): how much of the line each beneficiary ate.</param>
/// <param name="BundleSize">A bundle line (docs/SPRINT-50.md): how many one bundle holds; the quantity is a whole number of bundles.</param>
/// <param name="BundleTotal">The price of one bundle.</param>
/// <param name="ServiceCharge">The service charge line (Sprint 08e Step 3): takes no sale discount and no special discount.</param>
public sealed record SaleLineDraft(
    Guid ProductId,
    string Sku,
    string Name,
    Guid UnitId,
    string UnitCode,
    Quantity Quantity,
    Quantity QuantityInBase,
    Money UnitPrice,
    Money ListPrice,
    LinePriceSource PriceSource,
    Money LineDiscount,
    Guid TaxCategoryId,
    TaxKind TaxKind,
    decimal TaxRate,
    bool TracksStock,
    Money UnitCost,
    bool ScPwdQualified = false,
    bool Bnpc = false,
    bool Returnable = true,
    string? Note = null,
    int? ParentLineNumber = null,
    IReadOnlyList<SpecialPick>? Picks = null,
    bool ServiceCharge = false,
    string? MealName = null,
    Money RecipeCost = default,
    SaleLineGadget? Gadget = null,
    Quantity? BundleSize = null,
    Money? BundleTotal = null)
{
    /// <summary>The line before discounts. A bundle counts whole bundles, so its set price is kept to the centavo.</summary>
    public Money Gross => BundleSize is { } size && BundleTotal is { } total
        ? new Money(SaleMath.Centavos(total.Amount * (Quantity.Value / size.Value)))
        : SaleMath.Gross(UnitPrice, Quantity);
}

/// <summary>Sprint 14: the units sold by serial, their warranty from the day of sale, and who sold the item.</summary>
/// <param name="Serials">Each unit's serial as <see cref="Gadgets.UnitSerial.Text"/>.</param>
public sealed record SaleLineGadget(IReadOnlyList<string>? Serials = null, Gadgets.WarrantyDates? Warranty = null, Guid? SalespersonId = null,
    string? SalespersonName = null);

/// <summary>Part of a line that one beneficiary of a group bill ate (Sprint 08e Step 3, pick items).</summary>
/// <param name="Beneficiary">0-based position of the beneficiary on the bill.</param>
public sealed record SpecialPick(int Beneficiary, decimal Quantity);

/// <summary>A beneficiary's part of a group SC/PWD bill, as the sale computed it.</summary>
public sealed record BeneficiaryShare(Money Gross, Money SpecialDiscount, Money VatExemption, Money Net);

/// <summary>Money handed over in one way of paying. Cash may be more than due (change); other methods may not.</summary>
public sealed record TenderDraft(string MethodCode, string MethodName, bool IsCash, Money Given, string? Reference);

/// <summary>Line money once the sale's discount is shared out and any special discount applied.</summary>
/// <param name="VatExemption">VAT taken off a VAT-inclusive price because the line is sold VAT-exempt (SC/PWD).</param>
/// <param name="SpecialShare">Part of the line's amount that got the special discount (1 = all; less for group bills).</param>
/// <param name="SpecialGross">The line amount the special discount was worked out on (VAT-inclusive).</param>
public sealed record ComputedLine(Money Gross, Money LineDiscount, Money SaleDiscountShare, Money Net, Money Vat,
    SpecialDiscountKind? SpecialKind, Money SpecialDiscount, Money VatExemption, decimal SpecialShare = 1m, Money SpecialGross = default);

/// <summary>Sale totals. <c>VatableSales + Vat + VatExemptSales + ZeroRatedSales = Total</c> always holds.</summary>
public sealed record SaleTotals(Money Gross, Money LineDiscounts, Money SaleDiscount, Money Total, Money VatableSales, Money Vat,
    Money VatExemptSales, Money ZeroRatedSales, Money SpecialDiscounts, Money VatExemptions);

/// <summary>Centavo arithmetic for sales: line gross, discounts, the sale discount shared pro rata, VAT out of VAT-inclusive prices.</summary>
public static class SaleMath
{
    public static decimal Centavos(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    public static Money Gross(Money unitPrice, Quantity quantity) => new(Centavos(unitPrice.Amount * quantity.Value));

    /// <summary>Discount amount for a ₱ or % entry on a base amount (rounded to centavos, never more than the base).</summary>
    public static Money Discount(Money baseAmount, decimal value, bool percent)
    {
        if (value < 0 || (percent && value > 100))
        {
            throw new DomainException(percent ? "A discount is 0 to 100 %." : "A discount can't be negative.");
        }

        var amount = percent ? Centavos(baseAmount.Amount * value / 100m) : Centavos(value);
        if (amount > baseAmount.Amount)
        {
            throw new DomainException("The discount is more than the amount.");
        }

        return new Money(amount);
    }

    /// <summary>
    /// Computes lines and totals. With a <paramref name="special"/> discount, qualified lines get the main rate (VAT removed
    /// first when the rule exempts them: ₱112 → ₱100 → less 20 % → ₱80) and BNPC lines the smaller rate on purchases up to
    /// the remaining weekly cap. Special lines take no other discount (no double discount). On a group bill only the
    /// beneficiaries' part of a qualified line gets it (pro-rata share, or the picked quantity); the rest of the line stays
    /// VATable at the full price.
    /// </summary>
    public static (IReadOnlyList<ComputedLine> Lines, SaleTotals Totals) Compute(IReadOnlyList<SaleLineDraft> lines, Money saleDiscount,
        SpecialDiscountRequest? special = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var work = new List<LineWork>();
        var capLeft = special?.BnpcCapRemaining.Amount ?? 0m;
        foreach (var l in lines)
        {
            var gross = l.Gross;
            if (l.LineDiscount.IsNegative || l.LineDiscount > gross)
            {
                throw new DomainException($"{l.Name}: the discount is more than the line.");
            }

            var w = new LineWork { Gross = gross.Amount, LineDiscount = l.LineDiscount.Amount, Portion = gross.Amount };
            if (l.ServiceCharge && l.LineDiscount.Amount > 0)
            {
                throw new DomainException($"{l.Name}: the service charge takes no discount.");
            }

            if (l.Picks is { Count: > 0 } && (special is null || special.Split != GroupSplit.PickItems))
            {
                throw new DomainException($"{l.Name}: items are ticked for beneficiaries only when the group discount is by picked items.");
            }

            var share = special is null || l.ServiceCharge ? 0m
                : special.Split == GroupSplit.PickItems ? PickShare(l, special)
                : special.ProRataShare;
            if (special is not null && l.ScPwdQualified && special.QualifiedPercent > 0 && share > 0)
            {
                w.Kind = SpecialDiscountKind.Qualified;
                w.Share = share;
                var portion = share >= 1m ? gross.Amount : Centavos(gross.Amount * share);
                var exempt = special.VatExempt && l.TaxKind == TaxKind.Vat && l.TaxRate > 0;
                var baseAmount = exempt ? Centavos(portion / (1 + l.TaxRate)) : portion;
                w.Portion = portion;
                w.VatExemption = portion - baseAmount;
                w.VatExempted = exempt;
                w.Special = Centavos(baseAmount * special.QualifiedPercent / 100m);
            }
            else if (special is not null && l.Picks is { Count: > 0 } && !l.ScPwdQualified)
            {
                throw new DomainException($"{l.Name} does not get the SC/PWD discount, so it can't be ticked for a beneficiary.");
            }
            else if (special is not null && special.Split == GroupSplit.None && !l.ServiceCharge && l.Bnpc && special.BnpcPercent > 0
                     && capLeft > 0 && gross.Amount > 0)
            {
                w.Kind = SpecialDiscountKind.Bnpc;
                var covered = Math.Min(gross.Amount, capLeft);
                capLeft -= covered;
                w.Special = Centavos(covered * special.BnpcPercent / 100m);
            }

            if (w.Kind is not null && w.LineDiscount > 0)
            {
                throw new DomainException($"{l.Name}: remove the line discount; it already gets the special discount.");
            }

            work.Add(w);
        }

        // The sale discount is shared over ordinary lines only, by line amount; the last such line takes the rounding difference.
        var sharable = work.Select((w, i) => w.Kind is null && !lines[i].ServiceCharge ? w.Gross - w.LineDiscount : 0m).ToArray();
        var baseTotal = sharable.Sum();
        if (saleDiscount.IsNegative || saleDiscount.Amount > baseTotal)
        {
            throw new DomainException(baseTotal == 0 && saleDiscount.Amount > 0
                ? "A sale discount can't go on items that get the special discount."
                : "The sale discount is more than the sale.");
        }

        var lastIndex = Array.FindLastIndex(sharable, x => x > 0);
        var given = 0m;
        for (var i = 0; i < work.Count; i++)
        {
            if (baseTotal == 0 || sharable[i] == 0)
            {
                continue;
            }

            work[i].SaleShare = i == lastIndex ? saleDiscount.Amount - given : Centavos(saleDiscount.Amount * sharable[i] / baseTotal);
            given += work[i].SaleShare;
        }

        var computed = new List<ComputedLine>();
        decimal vatable = 0, vat = 0, exemptSales = 0, zero = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            var w = work[i];
            var net = w.Gross - w.LineDiscount - w.SaleShare - w.VatExemption - w.Special;
            decimal lineVat;
            if (w.VatExempted)
            {
                // The beneficiaries' part is VAT-exempt; the rest of a shared line stays VATable at the full price.
                var rest = w.Gross - w.Portion;
                lineVat = Centavos(rest * l.TaxRate / (1 + l.TaxRate));
                exemptSales += net - rest;
                vatable += rest - lineVat;
                vat += lineVat;
            }
            else if (l.TaxKind == TaxKind.VatExempt)
            {
                lineVat = 0m;
                exemptSales += net;
            }
            else if (l.TaxKind == TaxKind.Vat)
            {
                lineVat = l.TaxRate > 0 ? Centavos(net * l.TaxRate / (1 + l.TaxRate)) : 0m;
                vatable += net - lineVat;
                vat += lineVat;
            }
            else
            {
                lineVat = 0m;
                zero += net;
            }

            computed.Add(new ComputedLine(new Money(w.Gross), new Money(w.LineDiscount), new Money(w.SaleShare), new Money(net), new Money(lineVat),
                w.Kind, new Money(w.Special), new Money(w.VatExemption), w.Kind == SpecialDiscountKind.Qualified ? w.Share : 1m,
                new Money(w.Kind is null ? 0m : w.Kind == SpecialDiscountKind.Qualified ? w.Portion : w.Gross)));
        }

        var totals = new SaleTotals(
            new Money(work.Sum(x => x.Gross)),
            new Money(work.Sum(x => x.LineDiscount)),
            saleDiscount,
            new Money(computed.Sum(c => c.Net.Amount)),
            new Money(vatable),
            new Money(vat),
            new Money(exemptSales),
            new Money(zero),
            new Money(work.Sum(x => x.Special)),
            new Money(work.Sum(x => x.VatExemption)));
        return (computed, totals);
    }

    /// <summary>The picked part of a line: the beneficiaries' quantities over the line quantity (0 when nothing is ticked).</summary>
    private static decimal PickShare(SaleLineDraft l, SpecialDiscountRequest special)
    {
        if (l.Picks is not { Count: > 0 } picks)
        {
            return 0m;
        }

        if (picks.Any(p => p.Quantity <= 0 || p.Beneficiary < 0 || p.Beneficiary >= special.Beneficiaries))
        {
            throw new DomainException($"{l.Name}: tick a quantity more than zero for one of the beneficiaries.");
        }

        if (picks.Select(p => p.Beneficiary).Distinct().Count() != picks.Count)
        {
            throw new DomainException($"{l.Name}: each beneficiary is ticked once per item.");
        }

        var picked = picks.Sum(p => p.Quantity);
        if (picked > l.Quantity.Value)
        {
            throw new DomainException($"{l.Name}: the beneficiaries ate more than the {l.Quantity.Value:0.###} on the bill.");
        }

        return picked / l.Quantity.Value;
    }

    /// <summary>
    /// Splits the special discount of a group bill per beneficiary: by picked quantity, or in equal parts for pro-rata
    /// (the last beneficiary takes the centavo differences).
    /// </summary>
    public static IReadOnlyList<BeneficiaryShare> SplitByBeneficiary(IReadOnlyList<SaleLineDraft> lines, IReadOnlyList<ComputedLine> computed,
        SpecialDiscountRequest special)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(computed);
        ArgumentNullException.ThrowIfNull(special);
        var n = special.Beneficiaries;
        var gross = new decimal[n];
        var disc = new decimal[n];
        var exempt = new decimal[n];
        var net = new decimal[n];
        for (var i = 0; i < lines.Count; i++)
        {
            var c = computed[i];
            if (c.SpecialKind is null)
            {
                continue;
            }

            // The line's special part: its discounted amount after the VAT exemption and the discount.
            var lineNet = c.SpecialGross.Amount - c.VatExemption.Amount - c.SpecialDiscount.Amount;
            decimal[] weights;
            if (special.Split == GroupSplit.PickItems && lines[i].Picks is { Count: > 0 } picks)
            {
                weights = new decimal[n];
                foreach (var p in picks)
                {
                    weights[p.Beneficiary] += p.Quantity;
                }
            }
            else
            {
                weights = Enumerable.Repeat(1m, n).ToArray();
            }

            Allocate(c.SpecialGross.Amount, weights, gross);
            Allocate(c.SpecialDiscount.Amount, weights, disc);
            Allocate(c.VatExemption.Amount, weights, exempt);
            Allocate(lineNet, weights, net);
        }

        return Enumerable.Range(0, n).Select(b => new BeneficiaryShare(new Money(gross[b]), new Money(disc[b]), new Money(exempt[b]), new Money(net[b])))
            .ToList();
    }

    private static void Allocate(decimal amount, decimal[] weights, decimal[] into)
    {
        var total = weights.Sum();
        var last = Array.FindLastIndex(weights, w => w > 0);
        var given = 0m;
        for (var b = 0; b < weights.Length; b++)
        {
            if (weights[b] <= 0)
            {
                continue;
            }

            var part = b == last ? amount - given : Centavos(amount * weights[b] / total);
            into[b] += part;
            given += part;
        }
    }

    private sealed class LineWork
    {
        public decimal Gross { get; init; }

        public decimal LineDiscount { get; init; }

        public decimal SaleShare { get; set; }

        /// <summary>Part of the line amount that gets the special discount (VAT-inclusive).</summary>
        public decimal Portion { get; set; }

        public decimal Share { get; set; } = 1m;

        public SpecialDiscountKind? Kind { get; set; }

        public decimal Special { get; set; }

        public decimal VatExemption { get; set; }

        public bool VatExempted { get; set; }
    }
}

/// <summary>Sprint 06 parts of a sale: the terminal's invoice series number, the special discount and the buyer's details.</summary>
/// <param name="BuyerTinProtected">Buyer TIN, already field-encrypted by the Application layer.</param>
public sealed record SaleExtras(
    string? InvoiceNumber,
    SpecialDiscountRequest? Special = null,
    Guid? BeneficiaryId = null,
    string? BeneficiaryName = null,
    string? BuyerName = null,
    string? BuyerAddress = null,
    string? BuyerTinProtected = null,
    DiscountRecipient? DiscountRecipient = null,
    OrderType OrderType = OrderType.None,
    IReadOnlyList<GroupBeneficiary>? Group = null,
    SaleChannel? Channel = null,
    int GuestCount = 0,
    Guid? ServerUserId = null,
    string? OrderCode = null);

/// <summary>
/// The delivery channel of a delivery sale (Sprint 08e Step 4), typed in by hand: its name and commission % as they were at
/// the time of sale, and the app's own order number.
/// </summary>
public sealed record SaleChannel(Guid Id, string Name, string? OrderId, decimal CommissionPercent);

/// <summary>One beneficiary of a group SC/PWD bill, in the order entered (the first is also the sale's beneficiary).</summary>
public sealed record GroupBeneficiary(Guid BeneficiaryId, string Name);

/// <summary>
/// Who received a cashier or manager discount (Sprint 08b): for the store's own records only, never printed. Both parts
/// are optional; the ID number arrives field-encrypted with its last four characters for display.
/// </summary>
public sealed record DiscountRecipient(string? Name, string? IdProtected, string? IdLast4);

/// <summary>
/// A completed sale (immutable). Lines keep snapshots of the product at the time of sale; payments record what was
/// handed over and the change. A mistake is corrected by a <see cref="SaleVoid"/>, never by changing the sale.
/// </summary>
public sealed class Sale : Entity, ITenantOwned
{
    public const int MaxLines = 500;

    private readonly List<SaleLine> _lines = [];
    private readonly List<SalePayment> _payments = [];
    private readonly List<SaleBeneficiary> _beneficiaries = [];

    public Sale(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, string number, PriceMode priceMode, string? customerName,
        IReadOnlyList<SaleLineDraft> lines, Money saleDiscount, IReadOnlyList<TenderDraft> tenders, DateTimeOffset occurredAt, Guid? approvedBy,
        Guid? customerId = null, SaleExtras? extras = null)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(lines);
        extras ??= new SaleExtras(null);
        ArgumentNullException.ThrowIfNull(tenders);
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        Number = Guard.Required(number, "Sale number", 40);
        PriceMode = priceMode;
        CustomerName = Guard.Optional(customerName, "Customer name", 100);
        CustomerId = customerId == Guid.Empty ? null : customerId;
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
        Status = SaleStatus.Completed;
        if (lines.Count == 0)
        {
            throw new DomainException("The sale has no items.");
        }

        if (lines.Count > MaxLines)
        {
            throw new DomainException($"A sale can have at most {MaxLines} lines.");
        }

        foreach (var l in lines.Where(l => l.Quantity <= Quantity.Zero || l.UnitPrice.IsNegative))
        {
            throw new DomainException($"{l.Name}: the quantity must be more than zero and the price can't be negative.");
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].ParentLineNumber is { } parent && (parent < 1 || parent > i || lines[parent - 1].ParentLineNumber is not null))
            {
                throw new DomainException($"{lines[i].Name}: an add-on must come after the item it belongs to.");
            }
        }

        if (!Enum.IsDefined(extras.OrderType))
        {
            throw new DomainException("Unknown order type.");
        }

        OrderType = extras.OrderType;
        if (extras.Channel is { } channel)
        {
            if (OrderType != OrderType.Delivery)
            {
                throw new DomainException("A delivery channel goes only on a delivery order.");
            }

            ChannelId = Guard.NotEmpty(channel.Id, "Delivery channel");
            ChannelName = Guard.Required(channel.Name, "Channel name", 40);
            ChannelOrderId = Guard.Optional(channel.OrderId, "Channel order number", ChannelOrderIdMaxLength);
            if (channel.CommissionPercent is < 0 or > 100)
            {
                throw new DomainException("The channel commission is 0 to 100 %.");
            }

            ChannelCommissionPercent = channel.CommissionPercent;
        }

        if (extras.GuestCount is < 0 or > 500)
        {
            throw new DomainException("Guests are 0 to 500.");
        }

        GuestCount = extras.GuestCount;
        ServerUserId = extras.ServerUserId == Guid.Empty ? null : extras.ServerUserId;

        OrderCode = Guard.Optional(extras.OrderCode, "Order number", Food.OpenOrder.CodeMaxLength);
        InvoiceNumber = Guard.Optional(extras.InvoiceNumber, "Invoice number", 20);
        var (computed, totals) = SaleMath.Compute(lines, saleDiscount, extras.Special);
        if (extras.Special is not null)
        {
            if (computed.All(c => c.SpecialKind is null))
            {
                throw new DomainException("No item in this sale gets the special discount.");
            }

            SpecialDiscountType = Guard.Code(extras.Special.TypeCode, "Discount type");
            BeneficiaryId = extras.BeneficiaryId is { } b && b != Guid.Empty
                ? b
                : throw new DomainException("Enter the beneficiary's name and ID for the special discount.");
            BeneficiaryName = Guard.Required(extras.BeneficiaryName ?? string.Empty, "Beneficiary name", 100);
            extras.Special.ValidateGroup();
            SpecialSplit = extras.Special.Split;
            SpecialDiners = extras.Special.Split == GroupSplit.ProRata ? extras.Special.Diners : 0;
            if (extras.Special.Split != GroupSplit.None)
            {
                var group = extras.Group ?? [];
                if (group.Count != extras.Special.Beneficiaries || group[0].BeneficiaryId != BeneficiaryId)
                {
                    throw new DomainException("Enter each beneficiary of the group bill.");
                }

                if (group.Select(g => g.BeneficiaryId).Distinct().Count() != group.Count)
                {
                    throw new DomainException("A beneficiary is listed twice on this bill.");
                }

                var shares = SaleMath.SplitByBeneficiary(lines, computed, extras.Special);
                for (var i = 0; i < group.Count; i++)
                {
                    _beneficiaries.Add(new SaleBeneficiary(i + 1, group[i], shares[i]));
                }
            }
        }
        else if (lines.Any(l => l.Picks is { Count: > 0 }))
        {
            throw new DomainException("Items are ticked for beneficiaries only with a group SC/PWD discount.");
        }

        BuyerName = Guard.Optional(extras.BuyerName, "Buyer name", 120);
        BuyerAddress = Guard.Optional(extras.BuyerAddress, "Buyer address", 200);
        BuyerTinProtected = Guard.Optional(extras.BuyerTinProtected, "Buyer TIN", 500);
        for (var i = 0; i < lines.Count; i++)
        {
            _lines.Add(new SaleLine(i + 1, lines[i], computed[i]));
        }

        GrossTotal = totals.Gross;
        LineDiscounts = totals.LineDiscounts;
        SaleDiscount = totals.SaleDiscount;
        Total = totals.Total;
        VatableSales = totals.VatableSales;
        VatAmount = totals.Vat;
        VatExemptSales = totals.VatExemptSales;
        ZeroRatedSales = totals.ZeroRatedSales;
        SpecialDiscounts = totals.SpecialDiscounts;
        VatExemptions = totals.VatExemptions;
        ChannelCommission = ChannelId is null ? Money.Zero : new Money(SaleMath.Centavos(Total.Amount * ChannelCommissionPercent / 100m));
        if (extras.DiscountRecipient is { } recipient && LineDiscounts + SaleDiscount > Money.Zero)
        {
            DiscountRecipientName = Guard.Optional(recipient.Name, "Discount customer name", 100);
            DiscountRecipientIdProtected = Guard.Optional(recipient.IdProtected, "Discount customer ID", 500);
            DiscountRecipientIdLast4 = DiscountRecipientIdProtected is null ? null : Guard.Optional(recipient.IdLast4, "ID last 4", 4);
        }

        ApplyTenders(tenders);
        if (ChargedAmount > Money.Zero && CustomerId is null)
        {
            throw new DomainException("Choose the customer to charge.");
        }
    }

    private Sale() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>Per-device number, e.g. <c>SAL-1A2B3C4D-000123</c> (not a BIR invoice series).</summary>
    public string Number { get; private set; } = null!;

    /// <summary>The terminal's gap-free invoice series number (Sprint 06); null on sales made before it.</summary>
    public string? InvoiceNumber { get; private set; }

    /// <summary>The order number called out ("A27") of a fast order (Sprint 12); it is not part of any BIR series.</summary>
    public string? OrderCode { get; private set; }

    /// <summary>Special discount type code (SC, PWD…) when one was given.</summary>
    public string? SpecialDiscountType { get; private set; }

    public Guid? BeneficiaryId { get; private set; }

    /// <summary>Beneficiary name as printed on the document.</summary>
    public string? BeneficiaryName { get; private set; }

    public string? BuyerName { get; private set; }

    public string? BuyerAddress { get; private set; }

    /// <summary>Buyer TIN, field-encrypted.</summary>
    public string? BuyerTinProtected { get; private set; }

    /// <summary>Who got the cashier or manager discount (internal only, never printed).</summary>
    public string? DiscountRecipientName { get; private set; }

    /// <summary>Their ID number, field-encrypted.</summary>
    public string? DiscountRecipientIdProtected { get; private set; }

    public string? DiscountRecipientIdLast4 { get; private set; }

    public Money SpecialDiscounts { get; private set; }

    public Money VatExemptions { get; private set; }

    public PriceMode PriceMode { get; private set; }

    /// <summary>Dine-in, take-out or delivery (Sprint 08e); None for an ordinary store sale.</summary>
    public OrderType OrderType { get; private set; }

    public string? CustomerName { get; private set; }

    /// <summary>The customer (Sprint 05b); <see cref="CustomerName"/> stays as the snapshot of the name.</summary>
    public Guid? CustomerId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Manager who approved a discount or price override on this sale.</summary>
    public Guid? ApprovedBy { get; private set; }

    public SaleStatus Status { get; private set; }

    public Guid? VoidId { get; private set; }

    public Money GrossTotal { get; private set; }

    public Money LineDiscounts { get; private set; }

    public Money SaleDiscount { get; private set; }

    public Money Total { get; private set; }

    public Money VatableSales { get; private set; }

    public Money VatAmount { get; private set; }

    public Money VatExemptSales { get; private set; }

    public Money ZeroRatedSales { get; private set; }

    public Money Tendered { get; private set; }

    public Money Change { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public IReadOnlyList<SaleLine> Lines => _lines;

    public IReadOnlyList<SalePayment> Payments => _payments;

    /// <summary>Group SC/PWD bill (Sprint 08e Step 3): each beneficiary's part; empty for a one-beneficiary discount.</summary>
    public IReadOnlyList<SaleBeneficiary> Beneficiaries => _beneficiaries;

    /// <summary>Diners on a pro-rata group bill (0 otherwise).</summary>
    public int SpecialDiners { get; private set; }

    /// <summary>Group method of the special discount (None for a one-beneficiary discount).</summary>
    public GroupSplit SpecialSplit { get; private set; }

    public const int ChannelOrderIdMaxLength = 40;

    /// <summary>Delivery channel (Sprint 08e Step 4); null for walk-in, dine-in and take-out sales.</summary>
    public Guid? ChannelId { get; private set; }

    public string? ChannelName { get; private set; }

    /// <summary>The delivery app's own order number, typed in by the cashier.</summary>
    public string? ChannelOrderId { get; private set; }

    public decimal ChannelCommissionPercent { get; private set; }

    /// <summary>What the channel keeps of the total (for the commissions report; the customer pays the total).</summary>
    public Money ChannelCommission { get; private set; }

    /// <summary>Guests (covers) of the open order the sale paid; counted on its first payment only.</summary>
    public int GuestCount { get; private set; }

    /// <summary>Who opened the order the sale paid (the server); null for a sale rung up straight at the till.</summary>
    public Guid? ServerUserId { get; private set; }

    /// <summary>The service charge on the sale (its service charge line, after discounts).</summary>
    public Money ServiceChargeTotal => new(_lines.Where(l => l.PriceSource == LinePriceSource.ServiceCharge).Sum(l => l.Net.Amount));

    public Money CostTotal => new(_lines.Sum(l => l.CostAmount.Amount));

    /// <summary>Part of the total charged to the customer's account (utang).</summary>
    public Money ChargedAmount => new(_payments.Where(p => p.IsAccount).Sum(p => p.Amount.Amount));

    public void MarkVoided(Guid voidId)
    {
        if (Status != SaleStatus.Completed)
        {
            throw new DomainException("This sale is already voided.");
        }

        VoidId = Guard.NotEmpty(voidId, nameof(voidId));
        Status = SaleStatus.Voided;
        RowVersion++;
    }

    /// <summary>Non-cash first (never more than what is still due), then cash; cash beyond the total is change.</summary>
    private void ApplyTenders(IReadOnlyList<TenderDraft> tenders)
    {
        var due = Total.Amount;
        var number = 0;
        foreach (var t in tenders.Where(t => t.Given > Money.Zero).OrderBy(t => t.IsCash ? 1 : 0))
        {
            var applied = Math.Min(t.Given.Amount, due);
            if (!t.IsCash && t.Given.Amount > due)
            {
                throw new DomainException($"{t.MethodName} is more than the amount due.");
            }

            var change = t.IsCash ? t.Given.Amount - applied : 0m;
            if (applied <= 0 && change > 0)
            {
                // Cash given when nothing is due any more: all of it is change.
                applied = 0;
            }

            _payments.Add(new SalePayment(++number, t.MethodCode, t.MethodName, new Money(applied), t.Given, new Money(change), t.Reference));
            due -= applied;
        }

        if (due > 0)
        {
            throw new DomainException($"₱{due:#,##0.00} is still due.");
        }

        Tendered = new Money(_payments.Sum(p => p.Tendered.Amount));
        Change = new Money(_payments.Sum(p => p.Change.Amount));
    }
}

public sealed class SaleLine
{
    internal SaleLine(int lineNumber, SaleLineDraft d, ComputedLine c)
    {
        LineNumber = lineNumber;
        ProductId = Guard.NotEmpty(d.ProductId, nameof(d.ProductId));
        Sku = Guard.Required(d.Sku, "SKU", 30);
        Name = Guard.Required(d.Name, "Name", 120);
        UnitId = Guard.NotEmpty(d.UnitId, nameof(d.UnitId));
        UnitCode = Guard.Required(d.UnitCode, "Unit", 20);
        Quantity = d.Quantity;
        QuantityInBase = d.QuantityInBase;
        UnitPrice = d.UnitPrice;
        ListPrice = d.ListPrice;
        PriceSource = d.PriceSource;
        BundleSize = d.BundleSize;
        TaxCategoryId = d.TaxCategoryId;
        TaxKind = d.TaxKind;
        TaxRate = d.TaxRate;
        TracksStock = d.TracksStock;
        UnitCost = d.UnitCost;
        Gross = c.Gross;
        LineDiscount = c.LineDiscount;
        SaleDiscountShare = c.SaleDiscountShare;
        Net = c.Net;
        VatAmount = c.Vat;
        CostAmount = d.TracksStock ? new Money(SaleMath.Centavos(d.UnitCost.Amount * d.QuantityInBase.Value))
            : new Money(SaleMath.Centavos(d.RecipeCost.Amount));
        SpecialKind = c.SpecialKind;
        SpecialDiscount = c.SpecialDiscount;
        VatExemption = c.VatExemption;
        SpecialShare = c.SpecialKind is null ? 1m : decimal.Round(c.SpecialShare, 4);
        Returnable = d.Returnable;
        Note = Guard.Optional(d.Note, "Note", NoteMaxLength);
        ParentLineNumber = d.ParentLineNumber;
        MealName = Guard.Optional(d.MealName, "Meal", MealNameMaxLength);
        if (d.Gadget is { } gadget)
        {
            if (gadget.Serials is { Count: > 0 } serials)
            {
                if (serials.Count != d.QuantityInBase.Value)
                {
                    throw new DomainException($"{Name}: scan one serial number for each unit.");
                }

                SerialText = string.Join('\n', serials);
            }

            ReplaceUntil = gadget.Warranty?.ReplaceUntil;
            WarrantyUntil = gadget.Warranty?.Until;
            WarrantyBy = gadget.Warranty?.By;
            SalespersonId = gadget.SalespersonId == Guid.Empty ? null : gadget.SalespersonId;
            SalespersonName = SalespersonId is null ? null : Guard.Optional(gadget.SalespersonName, "Salesperson", 100);
        }
    }

    public const int NoteMaxLength = 100;
    public const int MealNameMaxLength = 40;

    private SaleLine() { }

    public int LineNumber { get; private set; }

    public Guid ProductId { get; private set; }

    public string Sku { get; private set; } = null!;

    /// <summary>Receipt name at the time of sale.</summary>
    public string Name { get; private set; } = null!;

    public Guid UnitId { get; private set; }

    public string UnitCode { get; private set; } = null!;

    public Quantity Quantity { get; private set; }

    public Quantity QuantityInBase { get; private set; }

    public Money UnitPrice { get; private set; }

    public Money ListPrice { get; private set; }

    public LinePriceSource PriceSource { get; private set; }

    /// <summary>How many one bundle holds, when the line was sold in bundles (docs/SPRINT-50.md).</summary>
    public Quantity? BundleSize { get; private set; }

    /// <summary>How many bundles the line is.</summary>
    public decimal? Bundles => BundleSize is { } size ? Quantity.Value / size.Value : null;

    public Guid TaxCategoryId { get; private set; }

    public TaxKind TaxKind { get; private set; }

    public decimal TaxRate { get; private set; }

    public bool TracksStock { get; private set; }

    public Money UnitCost { get; private set; }

    public Money Gross { get; private set; }

    public Money LineDiscount { get; private set; }

    public Money SaleDiscountShare { get; private set; }

    public Money Net { get; private set; }

    public Money VatAmount { get; private set; }

    public Money CostAmount { get; private set; }

    public SpecialDiscountKind? SpecialKind { get; private set; }

    public Money SpecialDiscount { get; private set; }

    public Money VatExemption { get; private set; }

    /// <summary>Part of the line that got the special discount (1 = all; a group bill's share or picked part, Sprint 08e Step 3).</summary>
    public decimal SpecialShare { get; private set; } = 1m;

    public bool Returnable { get; private set; } = true;

    /// <summary>Note on the item ("walang sibuyas", "Spicy"), printed under it (Sprint 08e).</summary>
    public string? Note { get; private set; }

    /// <summary>Line number of the item this add-on or set-meal choice belongs to; null for an ordinary line.</summary>
    public int? ParentLineNumber { get; private set; }

    /// <summary>The meal this item was sold as ("Burger meal"), with its parts as the lines under it (Sprint 12).</summary>
    public string? MealName { get; private set; }

    /// <summary>The serial of each unit, one per row (Sprint 14).</summary>
    public string? SerialText { get; private set; }

    public IReadOnlyList<string> Serials => SerialText?.Split('\n') ?? [];

    /// <summary>Warranty of the item as it was on the day of sale (Sprint 14).</summary>
    public DateOnly? ReplaceUntil { get; private set; }

    public DateOnly? WarrantyUntil { get; private set; }

    public Gadgets.WarrantyBy? WarrantyBy { get; private set; }

    public Gadgets.WarrantyDates? Warranty => ReplaceUntil is null && WarrantyUntil is null ? null
        : new Gadgets.WarrantyDates(ReplaceUntil, WarrantyUntil, WarrantyBy ?? Gadgets.WarrantyBy.Store);

    /// <summary>Who sold the item, when that is not simply the cashier (Sprint 14).</summary>
    public Guid? SalespersonId { get; private set; }

    public string? SalespersonName { get; private set; }
}

/// <summary>One beneficiary of a group SC/PWD bill and their part of its special discount (for the SC/PWD sales books).</summary>
public sealed class SaleBeneficiary
{
    internal SaleBeneficiary(int position, GroupBeneficiary person, BeneficiaryShare share)
    {
        Position = position;
        BeneficiaryId = Guard.NotEmpty(person.BeneficiaryId, "Beneficiary");
        Name = Guard.Required(person.Name, "Beneficiary name", 100);
        Gross = share.Gross;
        SpecialDiscount = share.SpecialDiscount;
        VatExemption = share.VatExemption;
        Net = share.Net;
    }

    private SaleBeneficiary() { }

    public int Position { get; private set; }

    public Guid BeneficiaryId { get; private set; }

    /// <summary>Name as printed on the document.</summary>
    public string Name { get; private set; } = null!;

    /// <summary>The beneficiary's part of the discounted items, before the discount (VAT-inclusive).</summary>
    public Money Gross { get; private set; }

    public Money SpecialDiscount { get; private set; }

    public Money VatExemption { get; private set; }

    public Money Net { get; private set; }
}

public sealed class SalePayment
{
    internal SalePayment(int lineNumber, string methodCode, string methodName, Money amount, Money tendered, Money change, string? reference)
    {
        LineNumber = lineNumber;
        MethodCode = Guard.Code(methodCode, "Payment method");
        MethodName = Guard.Required(methodName, "Payment method", 50);
        Amount = amount;
        Tendered = tendered;
        Change = change;
        Reference = Guard.Optional(reference, "Reference", 120);
    }

    private SalePayment() { }

    public int LineNumber { get; private set; }

    public string MethodCode { get; private set; } = null!;

    public string MethodName { get; private set; } = null!;

    /// <summary>Part of the sale total paid this way.</summary>
    public Money Amount { get; private set; }

    public Money Tendered { get; private set; }

    public Money Change { get; private set; }

    public string? Reference { get; private set; }

    public bool IsAccount => string.Equals(MethodCode, PaymentMethodSetting.AccountCode, StringComparison.Ordinal);
}

/// <summary>Cancels a completed sale (same day, manager approval). The sale stays as it was; stock goes back.</summary>
public sealed class SaleVoid : Entity, ITenantOwned
{
    public SaleVoid(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, string number, Guid saleId, string saleNumber,
        string reason, DateTimeOffset occurredAt, Guid? approvedBy, string? seriesNumber = null)
        : base(id)
    {
        SeriesNumber = Guard.Optional(seriesNumber, "Void number", 20);
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        Number = Guard.Required(number, "Void number", 40);
        SaleId = Guard.NotEmpty(saleId, nameof(saleId));
        SaleNumber = Guard.Required(saleNumber, "Sale number", 40);
        Reason = Guard.Required(reason, "Reason", 200);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
    }

    private SaleVoid() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public string Number { get; private set; } = null!;

    public Guid SaleId { get; private set; }

    public string SaleNumber { get; private set; } = null!;

    /// <summary>The terminal's void series number (Sprint 06).</summary>
    public string? SeriesNumber { get; private set; }

    public string Reason { get; private set; } = null!;

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }
}

/// <summary>A cart put aside on this device (no stock movement, no number). The cart is kept as JSON written by the Application layer.</summary>
public sealed class HeldCart : Entity, ITenantOwned
{
    public const int MaxJsonLength = 500_000;

    public HeldCart(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, string label, string cartJson, DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        Label = Guard.Required(label, "Label", 100);
        CartJson = Guard.Required(cartJson, "Cart", MaxJsonLength);
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
    }

    private HeldCart() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public string Label { get; private set; } = null!;

    public string CartJson { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }
}
