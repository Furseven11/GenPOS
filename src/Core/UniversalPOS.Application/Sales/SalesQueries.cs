using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>The day's sales of this store and sale details. Users without sales.view_all see only their own sales.</summary>
public sealed class SalesQueries(
    IAuthorizationService authorization,
    PermissionResolver permissionResolver,
    ISaleRepository sales,
    IUserRepository users,
    IBranchRepository branches,
    IOpenOrderRepository orders,
    IClock clock)
{
    public const int MaxRows = 1000;

    /// <param name="day">Store-local day; null = today.</param>
    public async Task<SalesDay> ListDayAsync(DateOnly? day = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var all = (await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.SalesViewAll);
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        var d = day ?? StoreTime.Day(clock.UtcNow, zone);
        var (from, to) = StoreTime.Bounds(d, zone);
        var rows = await sales.ListAsync(new SaleListQuery(actor.BranchId, from, to, all ? null : actor.UserId, MaxRows), cancellationToken);
        var people = (await users.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.DisplayName);
        var completed = rows.Where(s => s.Status == SaleStatus.Completed).ToList();
        var byMethod = completed.SelectMany(s => s.Payments)
            .GroupBy(p => p.MethodCode)
            .Select(g => new PaymentTotal(g.Key, g.First().MethodName, g.Sum(p => p.Amount.Amount), g.Count()))
            .OrderByDescending(p => p.Amount)
            .ToList();
        return new SalesDay(d,
            rows.Select(s => new SaleListRow(s.Id, s.Number, StoreTime.ToLocal(s.OccurredAt, zone), s.Total.Amount,
                string.Join(" + ", s.Payments.Where(p => p.Amount.Amount > 0).Select(p => p.MethodName)),
                people.GetValueOrDefault(s.UserId) ?? "?", s.Lines.Count, s.Status == SaleStatus.Voided, s.InvoiceNumber)).ToList(),
            completed.Count, completed.Sum(s => s.Total.Amount), rows.Where(s => s.Status == SaleStatus.Voided).Sum(s => s.Total.Amount),
            byMethod, all);
    }

    public async Task<SaleDetails> GetAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var sale = await sales.GetAsync(saleId, cancellationToken);
        if (sale is null || sale.TenantId != actor.TenantId || sale.BranchId != actor.BranchId)
        {
            throw new ValidationException("Sale not found.");
        }

        var mine = await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, cancellationToken);
        if (sale.UserId != actor.UserId && !mine.Has(Permissions.SalesViewAll))
        {
            throw new ValidationException("Sale not found.");
        }

        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        var saleVoid = sale.Status == SaleStatus.Voided ? await sales.GetVoidAsync(sale.Id, cancellationToken) : null;
        var cashier = (await users.GetAsync(sale.UserId, cancellationToken))?.DisplayName ?? "?";
        var returns = await sales.ListReturnsAsync(sale.Id, cancellationToken);
        return new SaleDetails(sale.Id, sale.Number, StoreTime.ToLocal(sale.OccurredAt, zone), cashier, sale.CustomerName, sale.PriceMode,
            sale.Lines.Select(l => new SaleLineView(l.LineNumber, l.Name, l.Sku, l.UnitCode, l.Quantity.Value, l.UnitPrice.Amount, l.ListPrice.Amount,
                l.PriceSource, l.LineDiscount.Amount + l.SaleDiscountShare.Amount, l.Net.Amount, l.Note, l.ParentLineNumber, l.MealName,
                l.Serials, l.Warranty?.Text(StoreTime.Day(sale.OccurredAt, zone)), l.SalespersonName)).ToList(),
            sale.Payments.Select(p => new SalePaymentView(p.MethodName, p.Amount.Amount, p.Tendered.Amount, p.Change.Amount, p.Reference)).ToList(),
            sale.GrossTotal.Amount, sale.LineDiscounts.Amount + sale.SaleDiscount.Amount, sale.Total.Amount, sale.VatAmount.Amount, sale.Change.Amount,
            sale.Status == SaleStatus.Voided, saleVoid?.SeriesNumber ?? saleVoid?.Number, saleVoid?.Reason,
            sale.Status == SaleStatus.Completed && returns.Count == 0 && StoreTime.Day(sale.OccurredAt, zone) == StoreTime.Day(clock.UtcNow, zone),
            sale.InvoiceNumber, sale.SpecialDiscountType, sale.SpecialDiscounts.Amount, sale.VatExemptions.Amount, returns.Sum(r => r.Total.Amount),
            returns.Count > 0, sale.BuyerName, RecipientText(sale), sale.OrderType, sale.OrderCode,
            sale.OrderCode is not null && await orders.GetBySaleAsync(sale.Id, cancellationToken) is
                { KitchenStatus: Domain.Food.KitchenStatus.Preparing or Domain.Food.KitchenStatus.Ready });
    }

    /// <summary>"Juan Cruz · ID ••••1234" (masked; the full ID number is never shown).</summary>
    internal static string? RecipientText(Sale sale) =>
        (sale.DiscountRecipientName, sale.DiscountRecipientIdLast4) switch
        {
            (null, null) => null,
            ({ } n, null) => n,
            (null, { } l) => "ID ••••" + l,
            ({ } n, { } l) => n + " · ID ••••" + l,
        };
}
