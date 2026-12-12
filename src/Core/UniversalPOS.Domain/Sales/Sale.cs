using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Sales;

public enum SaleStatus
{
    Completed = 1,
    Voided = 2,
}

/// <summary>A line as the till built it, before the sale computes totals, discounts shares and VAT.</summary>
/// <param name="UnitPrice">VAT-inclusive price of one <paramref name="UnitId"/>.</param>
/// <param name="ListPrice">The retail price before a break, wholesale or override.</param>
/// <param name="UnitCost">Average cost of one base unit at the time of sale (cost of goods sold).</param>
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
    Money UnitCost);

/// <summary>Money handed over in one way of paying. Cash may be more than due (change); other methods may not.</summary>
public sealed record TenderDraft(string MethodCode, string MethodName, bool IsCash, Money Given, string? Reference);

/// <summary>Line money once the sale's discount is shared out.</summary>
public sealed record ComputedLine(Money Gross, Money LineDiscount, Money SaleDiscountShare, Money Net, Money Vat);

public sealed record SaleTotals(Money Gross, Money LineDiscounts, Money SaleDiscount, Money Total, Money VatableSales, Money Vat,
    Money VatExemptSales, Money ZeroRatedSales);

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

    public static (IReadOnlyList<ComputedLine> Lines, SaleTotals Totals) Compute(IReadOnlyList<SaleLineDraft> lines, Money saleDiscount)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var afterLine = new List<(Money Gross, Money LineDiscount, Money Base)>();
        foreach (var l in lines)
        {
            var gross = Gross(l.UnitPrice, l.Quantity);
            if (l.LineDiscount.IsNegative || l.LineDiscount > gross)
            {
                throw new DomainException($"{l.Name}: the discount is more than the line.");
            }

            afterLine.Add((gross, l.LineDiscount, gross - l.LineDiscount));
        }

        var baseTotal = afterLine.Sum(x => x.Base.Amount);
        if (saleDiscount.IsNegative || saleDiscount.Amount > baseTotal)
        {
            throw new DomainException("The sale discount is more than the sale.");
        }

        // Share the sale discount by line amount; the last line with an amount takes the rounding difference.
        var shares = new decimal[lines.Count];
        var lastIndex = afterLine.FindLastIndex(x => x.Base.Amount > 0);
        var given = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            if (baseTotal == 0 || afterLine[i].Base.Amount == 0)
            {
                continue;
            }

            shares[i] = i == lastIndex ? saleDiscount.Amount - given : Centavos(saleDiscount.Amount * afterLine[i].Base.Amount / baseTotal);
            given += shares[i];
        }

        var computed = new List<ComputedLine>();
        decimal vatable = 0, vat = 0, exempt = 0, zero = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var net = afterLine[i].Base.Amount - shares[i];
            var l = lines[i];
            var lineVat = l.TaxKind == TaxKind.Vat && l.TaxRate > 0 ? Centavos(net * l.TaxRate / (1 + l.TaxRate)) : 0m;
            switch (l.TaxKind)
            {
                case TaxKind.Vat:
                    vatable += net - lineVat;
                    vat += lineVat;
                    break;
                case TaxKind.VatExempt:
                    exempt += net;
                    break;
                default:
                    zero += net;
                    break;
            }

            computed.Add(new ComputedLine(afterLine[i].Gross, afterLine[i].LineDiscount, new Money(shares[i]), new Money(net), new Money(lineVat)));
        }

        var totals = new SaleTotals(
            new Money(afterLine.Sum(x => x.Gross.Amount)),
            new Money(afterLine.Sum(x => x.LineDiscount.Amount)),
            saleDiscount,
            new Money(computed.Sum(c => c.Net.Amount)),
            new Money(vatable),
            new Money(vat),
            new Money(exempt),
            new Money(zero));
        return (computed, totals);
    }
}

/// <summary>
/// A completed sale (immutable). Lines keep snapshots of the product at the time of sale; payments record what was
/// handed over and the change. A mistake is corrected by a <see cref="SaleVoid"/>, never by changing the sale.
/// </summary>
public sealed class Sale : Entity, ITenantOwned
{
    public const int MaxLines = 500;

    private readonly List<SaleLine> _lines = [];
    private readonly List<SalePayment> _payments = [];

    public Sale(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, string number, PriceMode priceMode, string? customerName,
        IReadOnlyList<SaleLineDraft> lines, Money saleDiscount, IReadOnlyList<TenderDraft> tenders, DateTimeOffset occurredAt, Guid? approvedBy,
        Guid? customerId = null)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(lines);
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

        var (computed, totals) = SaleMath.Compute(lines, saleDiscount);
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

    public PriceMode PriceMode { get; private set; }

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
        CostAmount = d.TracksStock ? new Money(SaleMath.Centavos(d.UnitCost.Amount * d.QuantityInBase.Value)) : Money.Zero;
    }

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
        Reference = Guard.Optional(reference, "Reference", 60);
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
        string reason, DateTimeOffset occurredAt, Guid? approvedBy)
        : base(id)
    {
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
