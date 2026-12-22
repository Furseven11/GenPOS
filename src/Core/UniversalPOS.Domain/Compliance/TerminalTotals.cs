using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Compliance;

/// <summary>What one document adds to a terminal's running totals. Sales add, voids and returns add to their own totals.</summary>
public sealed record TotalsDelta(
    Money GrossSales,
    Money RegularDiscounts,
    Money SpecialDiscounts,
    Money VatExemptions,
    Money NetSales,
    Money VatableSales,
    Money Vat,
    Money VatExemptSales,
    Money ZeroRatedSales,
    Money Voids,
    Money Returns,
    int Invoices,
    int VoidCount,
    int ReturnCount)
{
    public static TotalsDelta ForSale(Sales.Sale sale)
    {
        ArgumentNullException.ThrowIfNull(sale);
        return new TotalsDelta(sale.GrossTotal, sale.LineDiscounts + sale.SaleDiscount, sale.SpecialDiscounts, sale.VatExemptions, sale.Total,
            sale.VatableSales, sale.VatAmount, sale.VatExemptSales, sale.ZeroRatedSales, Money.Zero, Money.Zero, 1, 0, 0);
    }

    public static TotalsDelta ForVoid(Sales.Sale sale)
    {
        ArgumentNullException.ThrowIfNull(sale);
        return new TotalsDelta(Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero,
            sale.Total, Money.Zero, 0, 1, 0);
    }

    public static TotalsDelta ForReturn(Sales.SaleReturn saleReturn)
    {
        ArgumentNullException.ThrowIfNull(saleReturn);
        return new TotalsDelta(Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero,
            Money.Zero, saleReturn.Total, 0, 0, 1);
    }
}

/// <summary>An append-only increment of a terminal's totals, one per sale, void or return.</summary>
public sealed class TerminalTotalEntry : Entity, ITenantOwned
{
    public TerminalTotalEntry(Guid id, Guid tenantId, Guid branchId, Guid deviceId, string documentType, Guid documentId, string documentNumber,
        TotalsDelta delta, Money grandTotalAfter, DateTimeOffset occurredAt, long sequence = 0)
        : base(id)
    {
        Sequence = sequence;
        ArgumentNullException.ThrowIfNull(delta);
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        DocumentType = Guard.Required(documentType, "Document type", 20);
        DocumentId = Guard.NotEmpty(documentId, nameof(documentId));
        DocumentNumber = Guard.Required(documentNumber, "Document number", 40);
        GrossSales = delta.GrossSales;
        RegularDiscounts = delta.RegularDiscounts;
        SpecialDiscounts = delta.SpecialDiscounts;
        VatExemptions = delta.VatExemptions;
        NetSales = delta.NetSales;
        VatableSales = delta.VatableSales;
        Vat = delta.Vat;
        VatExemptSales = delta.VatExemptSales;
        ZeroRatedSales = delta.ZeroRatedSales;
        Voids = delta.Voids;
        Returns = delta.Returns;
        Invoices = delta.Invoices;
        VoidCount = delta.VoidCount;
        ReturnCount = delta.ReturnCount;
        GrandTotalAfter = grandTotalAfter;
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
    }

    private TerminalTotalEntry() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public string DocumentType { get; private set; } = null!;

    public Guid DocumentId { get; private set; }

    public string DocumentNumber { get; private set; } = null!;

    public Money GrossSales { get; private set; }

    public Money RegularDiscounts { get; private set; }

    public Money SpecialDiscounts { get; private set; }

    public Money VatExemptions { get; private set; }

    public Money NetSales { get; private set; }

    public Money VatableSales { get; private set; }

    public Money Vat { get; private set; }

    public Money VatExemptSales { get; private set; }

    public Money ZeroRatedSales { get; private set; }

    public Money Voids { get; private set; }

    public Money Returns { get; private set; }

    public int Invoices { get; private set; }

    public int VoidCount { get; private set; }

    public int ReturnCount { get; private set; }

    public Money GrandTotalAfter { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Position in the terminal's totals (1, 2, 3 ...); a Z-reading covers a range of these.</summary>
    public long Sequence { get; private set; }
}

/// <summary>
/// A terminal's running totals: a projection of <see cref="TerminalTotalEntry"/>s. The accumulated grand total is the
/// sum of all net sales ever recorded on the terminal and never goes down (voids and returns have their own totals).
/// </summary>
public sealed class TerminalTotalBalance : Entity, ITenantOwned
{
    public TerminalTotalBalance(Guid id, Guid tenantId, Guid deviceId, DateTimeOffset now)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UpdatedAt = Guard.Utc(now, nameof(now));
    }

    private TerminalTotalBalance() { }

    public Guid TenantId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Money GrandTotal { get; private set; }

    public Money GrossSales { get; private set; }

    public Money RegularDiscounts { get; private set; }

    public Money SpecialDiscounts { get; private set; }

    public Money VatExemptions { get; private set; }

    public Money VatableSales { get; private set; }

    public Money Vat { get; private set; }

    public Money VatExemptSales { get; private set; }

    public Money ZeroRatedSales { get; private set; }

    public Money Voids { get; private set; }

    public Money Returns { get; private set; }

    public long Invoices { get; private set; }

    public long VoidCount { get; private set; }

    public long ReturnCount { get; private set; }

    public long EntryCount { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; } = 1;

    /// <summary>Applies a document and returns the entry to save with it.</summary>
    public TerminalTotalEntry Apply(Guid entryId, Guid branchId, string documentType, Guid documentId, string documentNumber, TotalsDelta d,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (d.NetSales.IsNegative || d.Voids.IsNegative || d.Returns.IsNegative)
        {
            throw new DomainException("Terminal totals only grow; corrections are voids and returns.");
        }

        GrandTotal += d.NetSales;
        GrossSales += d.GrossSales;
        RegularDiscounts += d.RegularDiscounts;
        SpecialDiscounts += d.SpecialDiscounts;
        VatExemptions += d.VatExemptions;
        VatableSales += d.VatableSales;
        Vat += d.Vat;
        VatExemptSales += d.VatExemptSales;
        ZeroRatedSales += d.ZeroRatedSales;
        Voids += d.Voids;
        Returns += d.Returns;
        Invoices += d.Invoices;
        VoidCount += d.VoidCount;
        ReturnCount += d.ReturnCount;
        EntryCount++;
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
        return new TerminalTotalEntry(entryId, TenantId, branchId, DeviceId, documentType, documentId, documentNumber, d, GrandTotal, now, EntryCount);
    }

    /// <summary>
    /// A replacement terminal continues a lost or retired one (Sprint 10 Step 3c, restore from the cloud): it starts from the
    /// old terminal's accumulated totals, so the grand total is never reset. Only before this terminal issued anything.
    /// </summary>
    public void CarryOver(TerminalCarryOver c, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (EntryCount != 0 || GrandTotal.Amount != 0m)
        {
            throw new DomainException("This terminal already has its own totals; it can't continue another one.");
        }

        if (c.GrandTotal.IsNegative || c.Voids.IsNegative || c.Returns.IsNegative || c.Invoices < 0 || c.VoidCount < 0 || c.ReturnCount < 0)
        {
            throw new DomainException("The old terminal's totals can't be negative.");
        }

        GrandTotal = c.GrandTotal;
        GrossSales = c.GrossSales;
        RegularDiscounts = c.RegularDiscounts;
        SpecialDiscounts = c.SpecialDiscounts;
        VatExemptions = c.VatExemptions;
        VatableSales = c.VatableSales;
        Vat = c.Vat;
        VatExemptSales = c.VatExemptSales;
        ZeroRatedSales = c.ZeroRatedSales;
        Voids = c.Voids;
        Returns = c.Returns;
        Invoices = c.Invoices;
        VoidCount = c.VoidCount;
        ReturnCount = c.ReturnCount;
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }
}

/// <summary>The accumulated totals a replacement terminal starts from.</summary>
public sealed record TerminalCarryOver(
    Money GrandTotal,
    Money GrossSales,
    Money RegularDiscounts,
    Money SpecialDiscounts,
    Money VatExemptions,
    Money VatableSales,
    Money Vat,
    Money VatExemptSales,
    Money ZeroRatedSales,
    Money Voids,
    Money Returns,
    long Invoices,
    long VoidCount,
    long ReturnCount);
