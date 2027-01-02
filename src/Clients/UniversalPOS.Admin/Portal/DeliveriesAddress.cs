using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Reports;

namespace UniversalPOS.Admin.Portal;

/// <summary>The choices of the Delivery report in its address, which the page and its file share (docs/SPRINT-54.md).</summary>
public static class DeliveriesAddress
{
    public static readonly IReadOnlyList<(DeliveryShow Show, string Key, string Name)> Shows =
        [(DeliveryShow.All, "all", "Paid and not paid"), (DeliveryShow.Paid, "paid", "Paid"), (DeliveryShow.ToPay, "topay", "Still to pay")];

    public static PortalDeliveryFilter Read(IQueryCollection query)
    {
        ArgumentNullException.ThrowIfNull(query);
        string? Get(string key) => query[key].FirstOrDefault();
        return new PortalDeliveryFilter(Address.Id(Get("store")), Get("period") is { Length: > 0 } period ? PortalPeriod.Parse(period) : PortalPeriodKind.ThisMonth,
            InventoryAddress.Day(Get("from")), InventoryAddress.Day(Get("to")), PortalServices.Read(Get("service")),
            new DeliveryFilter(Address.Text(Get("supplier")), Shows.FirstOrDefault(s => s.Key == Get("show")).Show, Address.Text(Get("q"))));
    }

    /// <summary>The choices on the page as an address, starting with "?". The service is in it too.</summary>
    public static string Query(PortalDeliveriesView view, int page = 1)
    {
        ArgumentNullException.ThrowIfNull(view);
        return Query(view, view.OwnDates ? null : view.Period, view.Store?.Id) + (page > 1 ? $"&page={page}" : string.Empty);
    }

    /// <param name="period">null: the owner's own dates stay.</param>
    public static string Query(PortalDeliveriesView view, PortalPeriodKind? period, Guid? store)
    {
        ArgumentNullException.ThrowIfNull(view);
        return "?" + (period is { } p ? "period=" + PortalPeriod.Key(p) : $"from={InventoryAddress.Text(view.From)}&to={InventoryAddress.Text(view.To)}")
            + (store is { } s ? "&store=" + s : string.Empty) + (view.Service is { } service ? "&service=" + PortalServices.Key(service) : string.Empty)
            + (view.Filter.Supplier is { } name ? "&supplier=" + Uri.EscapeDataString(name) : string.Empty)
            + (view.Filter.Show == DeliveryShow.All ? string.Empty : "&show=" + Shows.First(x => x.Show == view.Filter.Show).Key)
            + (view.Filter.Words is { } words ? "&q=" + Uri.EscapeDataString(words) : string.Empty);
    }

    public static string Kind(DeliveryPaid paid) => paid switch
    {
        DeliveryPaid.Paid => "success",
        DeliveryPaid.Partly => "warning",
        DeliveryPaid.NotPaid => "error",
        _ => "neutral",
    };
}
