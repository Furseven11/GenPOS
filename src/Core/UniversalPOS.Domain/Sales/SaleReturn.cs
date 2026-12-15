using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Sales;

/// <summary>What to take back from one sale line.</summary>
/// <param name="Restock">The item goes back on the shelf; otherwise no stock comes back (damaged, thrown away).</param>
public sealed record ReturnLineDraft(int SaleLineNumber, Quantity Quantity, bool Restock);

/// <summary>What earlier returns already took back from a sale line.</summary>
public sealed record ReturnedSoFar(Quantity Quantity, Money Amount, Money Vat);

/// <summary>
/// Items taken back from a completed sale and the refund (Sprint 06). It has its own series number and refers to the
/// original invoice; the sale itself is never changed. Partial quantities refund the line's net amount pro rata; the
/// last return of a line refunds exactly what is left, so returns never add up to more than was paid.
/// </summary>
public sealed class SaleReturn : Entity, ITenantOwned
{
    private readonly List<SaleReturnLine> _lines = [];

    public SaleReturn(Guid id, Guid branchId, Guid deviceId, Guid userId, string number, string? seriesNumber, Sale sale,
        IReadOnlyList<ReturnLineDraft> lines, IReadOnlyDictionary<int, ReturnedSoFar> returned, string refundMethodCode,
        string refundMethodName, string reason, int windowDays, DateTimeOffset occurredAt, Guid? approvedBy)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(sale);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(returned);
        TenantId = sale.TenantId;
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        Number = Guard.Required(number, "Return number", 40);
        SeriesNumber = Guard.Optional(seriesNumber, "Return number", 20);
        SaleId = sale.Id;
        SaleNumber = sale.Number;
        OriginalInvoiceNumber = sale.InvoiceNumber;
        CustomerId = sale.CustomerId;
        RefundMethodCode = Guard.Code(refundMethodCode, "Refund method");
        RefundMethodName = Guard.Required(refundMethodName, "Refund method", 50);
        Reason = Guard.Required(reason, "Reason", 200);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
        if (sale.Status != SaleStatus.Completed)
        {
            throw new DomainException("A voided sale can't take returns.");
        }

        if (occurredAt < sale.OccurredAt || occurredAt - sale.OccurredAt > TimeSpan.FromDays(windowDays))
        {
            throw new DomainException($"Returns are taken within {windowDays} days of the sale.");
        }

        if (lines.Count == 0 || lines.Select(l => l.SaleLineNumber).Distinct().Count() != lines.Count)
        {
            throw new DomainException("Choose the items to return, each once.");
        }

        var number2 = 0;
        foreach (var d in lines.OrderBy(l => l.SaleLineNumber))
        {
            var line = sale.Lines.FirstOrDefault(l => l.LineNumber == d.SaleLineNumber)
                ?? throw new DomainException($"Line {d.SaleLineNumber} is not on the sale.");
            if (!line.Returnable)
            {
                throw new DomainException($"{line.Name} can't be returned.");
            }

            var before = returned.TryGetValue(line.LineNumber, out var r) ? r : new ReturnedSoFar(Quantity.Zero, Money.Zero, Money.Zero);
            if (d.Quantity <= Quantity.Zero || before.Quantity.Value + d.Quantity.Value > line.Quantity.Value)
            {
                var left = line.Quantity.Value - before.Quantity.Value;
                throw new DomainException($"{line.Name}: you can return up to {left:0.####} {line.UnitCode}.");
            }

            _lines.Add(new SaleReturnLine(++number2, line, d, before));
        }

        Total = new Money(_lines.Sum(l => l.Amount.Amount));
        VatAmount = new Money(_lines.Sum(l => l.Vat.Amount));
    }

    private SaleReturn() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>Internal per-device reference, e.g. RET-1A2B3C4D-000001.</summary>
    public string Number { get; private set; } = null!;

    /// <summary>The terminal's return series number.</summary>
    public string? SeriesNumber { get; private set; }

    public Guid SaleId { get; private set; }

    public string SaleNumber { get; private set; } = null!;

    public string? OriginalInvoiceNumber { get; private set; }

    public Guid? CustomerId { get; private set; }

    public string RefundMethodCode { get; private set; } = null!;

    public string RefundMethodName { get; private set; } = null!;

    public string Reason { get; private set; } = null!;

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    /// <summary>Refund (VAT-inclusive).</summary>
    public Money Total { get; private set; }

    public Money VatAmount { get; private set; }

    public IReadOnlyList<SaleReturnLine> Lines => _lines;

    public bool ToAccount => string.Equals(RefundMethodCode, PaymentMethodSetting.AccountCode, StringComparison.Ordinal);
}

public sealed class SaleReturnLine
{
    internal SaleReturnLine(int lineNumber, SaleLine line, ReturnLineDraft d, ReturnedSoFar before)
    {
        LineNumber = lineNumber;
        SaleLineNumber = line.LineNumber;
        ProductId = line.ProductId;
        Sku = line.Sku;
        Name = line.Name;
        UnitId = line.UnitId;
        UnitCode = line.UnitCode;
        Quantity = d.Quantity;
        Restock = d.Restock && line.TracksStock;
        TracksStock = line.TracksStock;
        var all = before.Quantity.Value + d.Quantity.Value == line.Quantity.Value;
        var share = d.Quantity.Value / line.Quantity.Value;
        QuantityInBase = new Quantity(line.QuantityInBase.Value * share);
        Amount = all ? line.Net - before.Amount : new Money(SaleMath.Centavos(line.Net.Amount * share));
        Vat = all ? line.VatAmount - before.Vat : new Money(SaleMath.Centavos(line.VatAmount.Amount * share));
        UnitCost = line.UnitCost;
        CostAmount = line.TracksStock ? new Money(SaleMath.Centavos(line.UnitCost.Amount * QuantityInBase.Value)) : Money.Zero;
    }

    private SaleReturnLine() { }

    public int LineNumber { get; private set; }

    public int SaleLineNumber { get; private set; }

    public Guid ProductId { get; private set; }

    public string Sku { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public Guid UnitId { get; private set; }

    public string UnitCode { get; private set; } = null!;

    public Quantity Quantity { get; private set; }

    public Quantity QuantityInBase { get; private set; }

    public bool Restock { get; private set; }

    public bool TracksStock { get; private set; }

    /// <summary>Refund for this line (VAT-inclusive).</summary>
    public Money Amount { get; private set; }

    public Money Vat { get; private set; }

    public Money UnitCost { get; private set; }

    public Money CostAmount { get; private set; }
}
