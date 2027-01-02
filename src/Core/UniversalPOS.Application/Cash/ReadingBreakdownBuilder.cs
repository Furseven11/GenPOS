using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Cash;

/// <summary>Works out the BIR parts of a reading: discounts per special type, and the taxes of its voids and returns.</summary>
public sealed class ReadingBreakdownBuilder(ISaleRepository sales, IComplianceSettingsRepository settings)
{
    /// <summary>Types always shown, also with nothing given.</summary>
    private static readonly string[] Always = ["SC", "PWD", "SOLO", "NAAC"];

    /// <summary>The breakdown of the documents a Z-reading covers.</summary>
    internal async Task<ReadingBreakdown> ForEntriesAsync(Guid tenantId, IReadOnlyList<TerminalTotalEntry> entries, CancellationToken ct)
    {
        List<Guid> Ids(string type) => entries.Where(e => e.DocumentType == type).Select(e => e.DocumentId).Distinct().ToList();
        var list = await sales.ListByIdsAsync(Ids(DocumentTypes.Sale), ct);
        return await BuildAsync(tenantId, list, Ids(DocumentTypes.Void), Ids(DocumentTypes.Return), ct);
    }

    /// <summary>The breakdown of a shift from its drawer movements.</summary>
    internal Task<ReadingBreakdown> ForMovementsAsync(Guid tenantId, IReadOnlyList<CashMovement> movements, IReadOnlyList<Sale> shiftSales,
        CancellationToken ct)
    {
        List<Guid> Ids(CashMovementKind kind) => movements.Where(m => m.Kind == kind).Select(m => m.DocumentId).Distinct().ToList();
        return BuildAsync(tenantId, shiftSales, Ids(CashMovementKind.SaleVoid), Ids(CashMovementKind.Return), ct);
    }

    private async Task<ReadingBreakdown> BuildAsync(Guid tenantId, IReadOnlyList<Sale> list, IReadOnlyCollection<Guid> voidIds,
        IReadOnlyCollection<Guid> returnIds, CancellationToken ct)
    {
        var rules = (await settings.GetAsync(tenantId, ct)).Rules;
        var voids = voidIds.Count == 0 ? [] : await sales.ListVoidsAsync(voidIds, ct);
        var returns = returnIds.Count == 0 ? [] : await sales.ListReturnsByIdsAsync(returnIds, ct);
        var known = list.ToDictionary(s => s.Id);
        var more = voids.Select(v => v.SaleId).Concat(returns.Select(r => r.SaleId)).Distinct().Where(id => !known.ContainsKey(id)).ToList();
        foreach (var s in more.Count == 0 ? [] : await sales.ListByIdsAsync(more, ct))
        {
            known[s.Id] = s;
        }

        var byType = list.Where(s => s.SpecialDiscountType is not null).GroupBy(s => s.SpecialDiscountType!.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.ToList());
        var codes = Always.Concat(byType.Keys.Order(StringComparer.Ordinal)).Distinct();
        var specials = codes.Select(c =>
        {
            var of = byType.GetValueOrDefault(c) ?? [];
            return new SpecialTotal(c, rules.FirstOrDefault(r => string.Equals(r.Code, c, StringComparison.OrdinalIgnoreCase))?.Name ?? c, of.Count,
                of.Sum(s => s.SpecialDiscounts.Amount), of.Sum(s => s.VatExemptions.Amount));
        }).ToList();
        var voidTax = voids.Where(v => known.ContainsKey(v.SaleId)).Select(v => known[v.SaleId])
            .Aggregate(TaxSplit.Zero, (t, s) => t.Plus(new TaxSplit(s.VatableSales.Amount, s.VatAmount.Amount, s.VatExemptSales.Amount, s.ZeroRatedSales.Amount)));
        var returnTax = returns.Aggregate(TaxSplit.Zero, (t, r) => t.Plus(Split(r, known.GetValueOrDefault(r.SaleId))));
        return new ReadingBreakdown(specials, voidTax, returnTax);
    }

    /// <summary>The taxes of a return, from the sale lines it gives back.</summary>
    internal static TaxSplit Split(SaleReturn r, Sale? sale)
    {
        var total = TaxSplit.Zero;
        foreach (var l in r.Lines)
        {
            var line = sale?.Lines.FirstOrDefault(x => x.LineNumber == l.SaleLineNumber);
            var (amount, vat) = (l.Amount.Amount, l.Vat.Amount);
            total = total.Plus(line?.TaxKind switch
            {
                Domain.Catalog.TaxKind.VatExempt => new TaxSplit(0, 0, amount, 0),
                Domain.Catalog.TaxKind.ZeroRated => new TaxSplit(0, 0, 0, amount),
                _ when line is not null && line.VatExemption.Amount > 0 => Shared(amount, vat, line.TaxRate),
                _ => new TaxSplit(amount - vat, vat, 0, 0),
            });
        }

        return total;
    }

    /// <summary>A line sold partly VAT-exempt (a shared SC/PWD item): the VATable part follows from its VAT, the rest was exempt.</summary>
    private static TaxSplit Shared(decimal amount, decimal vat, decimal rate)
    {
        var vatable = rate > 0 && vat > 0 ? Math.Min(amount - vat, decimal.Round(vat / rate, 2, MidpointRounding.AwayFromZero)) : 0m;
        return new TaxSplit(vatable, vat, amount - vatable - vat, 0);
    }
}
