using System.Globalization;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Reports;

namespace UniversalPOS.Admin.Portal;

/// <summary>The choices of the Inventory value page in its address, which the page and its file share (docs/SPRINT-52.md).</summary>
public static class InventoryAddress
{
    public const string DayFormat = "yyyy-MM-dd";

    public static readonly IReadOnlyList<(InventoryShow Show, string Key, string Name)> Shows =
    [
        (InventoryShow.All, "all", "All items"), (InventoryShow.Moved, "changed", "With changes"), (InventoryShow.Counted, "counted", "Counted"),
        (InventoryShow.Out, "out", "Out of stock"), (InventoryShow.NoCost, "nocost", "No cost"),
    ];

    public static PortalInventoryFilter Read(IQueryCollection query)
    {
        ArgumentNullException.ThrowIfNull(query);
        string? Get(string key) => query[key].FirstOrDefault();
        return new PortalInventoryFilter(Address.Id(Get("store")), Get("period") is { Length: > 0 } period ? PortalPeriod.Parse(period) : PortalPeriodKind.ThisMonth,
            Day(Get("from")), Day(Get("to")), PortalServices.Filter(Get("q"), Get("category"), Get("service")), Shows.FirstOrDefault(s => s.Key == Get("show")).Show);
    }

    /// <summary>The choices on the page as an address, starting with "?". The service is in it too.</summary>
    public static string Query(PortalInventoryView view, int page = 1)
    {
        ArgumentNullException.ThrowIfNull(view);
        return Query(view, view.OwnDates ? null : view.Period, view.Store?.Id) + (page > 1 ? "&page=" + page.ToString(CultureInfo.InvariantCulture) : string.Empty);
    }

    /// <param name="period">null: the owner's own dates stay.</param>
    public static string Query(PortalInventoryView view, PortalPeriodKind? period, Guid? store)
    {
        ArgumentNullException.ThrowIfNull(view);
        return "?" + (period is { } p ? "period=" + PortalPeriod.Key(p) : $"from={Text(view.From)}&to={Text(view.To)}")
            + (store is { } s ? "&store=" + s : string.Empty) + (view.Show == InventoryShow.All ? string.Empty : "&show=" + Shows.First(x => x.Show == view.Show).Key)
            + PortalServices.Query(view.Filter.Chosen);
    }

    public static string Text(DateOnly day) => day.ToString(DayFormat, CultureInfo.InvariantCulture);

    private static DateOnly? Day(string? text) => DateOnly.TryParseExact(text, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}
