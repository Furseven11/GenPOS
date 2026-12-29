namespace UniversalPOS.Application.Abstractions.Portal;

/// <summary>Where a sale was made: food is told by the order on the sale.</summary>
public enum PortalSaleKind
{
    Goods = 0,
    Carinderia = 1,
    FastFood = 2,
}

/// <summary>Money of one counter on one store-local day: sales (not voided) less returns, delivery-app and load commission.</summary>
/// <param name="Net">Sales less returns, VAT included.</param>
/// <param name="ServiceCommission">What load, e-wallet and bills providers paid the store. It is on no receipt.</param>
public sealed record PortalProfitDay(Guid BranchId, Guid DeviceId, PortalSaleKind Kind, DateOnly Day, decimal Net, decimal Vat, decimal Cost,
    decimal ChannelCommission, decimal ServiceCommission);

public sealed record PortalExpenseDay(Guid BranchId, DateOnly Day, decimal Amount);

/// <summary>What one counter sold of a product, less returns.</summary>
/// <param name="BareQuantity">Of that, sold for money with a recorded cost of zero.</param>
/// <param name="BareNet">The sales less VAT of <paramref name="BareQuantity"/>.</param>
/// <param name="AverageCost">The branch's average cost today, to estimate with. Null when there is none.</param>
public sealed record PortalProfitLine(Guid BranchId, Guid DeviceId, PortalSaleKind Kind, Guid ProductId, string Sku, string Name, decimal Net,
    decimal Vat, decimal Cost, decimal BareQuantity, decimal BareNet, decimal? AverageCost);
