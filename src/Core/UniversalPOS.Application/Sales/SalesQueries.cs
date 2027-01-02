using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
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
    IProductRepository products,
    Catalog.BusinessAreas areas,
    IClock clock)
{
    public const int MaxRows = 1000;

    /// <param name="day">Store-local day; null = today.</param>
    /// <param name="service">Only what this service sold (docs/SPRINT-39.md): of a receipt with goods of two, its own part.</param>
    public async Task<SalesDay> ListDayAsync(DateOnly? day = null, CancellationToken cancellationToken = default, BusinessArea? service = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.SalesSell, null, cancellationToken);
        var all = (await permissionResolver.ResolveAsync(actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.SalesViewAll);
        var zone = StoreTime.Zone((await branches.GetAsync(actor.BranchId, cancellationToken))?.TimeZone);
        var d = day ?? StoreTime.Day(clock.UtcNow, zone);
        var (from, to) = StoreTime.Bounds(d, zone);
        var rows = await sales.ListAsync(new SaleListQuery(actor.BranchId, from, to, all ? null : actor.UserId, MaxRows), cancellationToken);
        var people = (await users.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.DisplayName);
        var parts = await PartsAsync(actor, rows, cancellationToken);
        var active = await areas.ActiveAsync(actor.TenantId, cancellationToken);
        var totals = rows.Where(s => s.Status == SaleStatus.Completed).SelectMany(s => parts[s.Id].Select(p => (Service: p.Key, Amount: Shared(s) ? p.Value.Net : s.Total.Amount)))
            .GroupBy(p => p.Service).ToDictionary(g => g.Key, g => (Count: g.Count(), Amount: g.Sum(p => p.Amount)));
        var byService = Catalog.BusinessAreas.Each(BusinessArea.All).Where(a => (active & a) != 0 || totals.ContainsKey(a))
            .Select(a => new ServiceSales(a, totals.GetValueOrDefault(a).Count, totals.GetValueOrDefault(a).Amount)).ToList();
        if (service is { } one)
        {
            rows = rows.Where(s => parts[s.Id].ContainsKey(one)).ToList();
        }

        bool Shared(Sale s) => parts[s.Id].Count > 1;
        decimal Amount(Sale s) => service is { } own && Shared(s) ? parts[s.Id][own].Net : s.Total.Amount;
        var completed = rows.Where(s => s.Status == SaleStatus.Completed).ToList();


        // A payment is for the whole receipt, so with one of two services in the list the split by method can't be told.
        var byMethod = (service is not null && completed.Exists(Shared) ? [] : completed).SelectMany(s => s.Payments)
            .GroupBy(p => p.MethodCode)
            .Select(g => new PaymentTotal(g.Key, g.First().MethodName, g.Sum(p => p.Amount.Amount), g.Count()))
            .OrderByDescending(p => p.Amount)
            .ToList();
        return new SalesDay(d,
            rows.Select(s => new SaleListRow(s.Id, s.Number, StoreTime.ToLocal(s.OccurredAt, zone), Amount(s),
                string.Join(" + ", s.Payments.Where(p => p.Amount.Amount > 0).Select(p => p.MethodName)),
                people.GetValueOrDefault(s.UserId) ?? "?", service is { } mine && Shared(s) ? parts[s.Id][mine].Lines : s.Lines.Count,
                s.Status == SaleStatus.Voided, s.InvoiceNumber)
            {
                Services = parts[s.Id].Keys.Aggregate(BusinessArea.None, (sum, a) => sum | a),
                OrderText = s.OrderType == OrderType.None ? null : Cash.ReadingCalculator.TypeName(s.OrderType) + (s.OrderCode is { } code ? $", {code}" : string.Empty),
            }).ToList(),
            completed.Count, completed.Sum(Amount), rows.Where(s => s.Status == SaleStatus.Voided).Sum(Amount), byMethod, all) { ByService = byService };
    }

    /// <summary>
    /// What each service sold on each receipt, as the reports count it: food is told by the order on the sale, goods of the Store
    /// and of Computers by the product.
    /// </summary>
    private async Task<Dictionary<Guid, Dictionary<BusinessArea, (decimal Net, int Lines)>>> PartsAsync(Actor actor, IReadOnlyList<Sale> list, CancellationToken ct)
    {
        var active = await areas.ActiveAsync(actor.TenantId, ct);
        var goods = list.Where(s => s.OrderType == OrderType.None && s.OrderCode is null).SelectMany(s => s.Lines).Select(l => l.ProductId).ToHashSet();
        var used = goods.Count == 0 ? [] : (await products.ListByIdsAsync(goods, ct)).ToDictionary(p => p.Id, p => p.Areas);
        BusinessArea Of(Sale s, Guid product) => s.OrderCode is not null ? BusinessArea.FastFood
            : s.OrderType != OrderType.None ? BusinessArea.Carinderia
            : ServiceRules.OnSellTill(active, used.GetValueOrDefault(product, BusinessArea.Store));
        return list.ToDictionary(s => s.Id, s => s.Lines.GroupBy(l => Of(s, l.ProductId)).ToDictionary(g => g.Key, g => (g.Sum(l => l.Net.Amount), g.Count())));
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
                l.Serials, l.Warranty?.Text(StoreTime.Day(sale.OccurredAt, zone)), l.SalespersonName)
            {
                BundleText = l.BundleSize is { } size ? BundleWords.Sold(l.Quantity.Value, size.Value, l.UnitCode, l.Gross.Amount / l.Bundles!.Value) : null,
            }).ToList(),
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
