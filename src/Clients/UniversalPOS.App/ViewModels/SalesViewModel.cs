using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

public sealed record SaleRow(SaleListRow Sale)
{
    public string Number => Sale.Number;

    public string Total => Numbers.Money(Sale.Total);

    public bool IsVoided => Sale.IsVoided;

    public string Detail => string.Join(" · ", new[]
    {
        Sale.OccurredAt.ToString("h:mm tt", System.Globalization.CultureInfo.CurrentCulture),
        ShowServices ? string.Join(" + ", BusinessAreas.Each(Sale.Services).Select(BusinessAreas.Title)) : null,
        Sale.OrderText,
        Sale.Payment,
        Sale.LineCount == 1 ? "1 line" : $"{Sale.LineCount} lines",
        Sale.CashierName,
    }.Where(t => !string.IsNullOrEmpty(t)));

    /// <summary>In the list of the whole business: which service sold it.</summary>
    public bool ShowServices { get; init; }
}

/// <summary>What one service sold on the day; a tap opens its own list.</summary>
public sealed record ServiceSalesRow(ServiceSales Sales)
{
    public string Icon => BusinessHub.All.FirstOrDefault(h => h.Area == Sales.Service)?.Icon ?? Resources.Styles.Icons.Sell;

    public string Title => BusinessAreas.Title(Sales.Service);

    public string Amount => Numbers.Money(Sales.Amount);

    public string Count => Sales.Count == 1 ? "1 sale" : $"{Sales.Count} sales";
}

/// <summary>
/// The day's sales: of one service in its Sales module, or of all of them in "All sales" with a total for each (docs/SPRINT-39.md).
/// The whole branch (own sales only without sales.view_all), with totals by payment method.
/// </summary>
public sealed partial class SalesViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private DateOnly? _day;

    public ObservableCollection<SaleRow> Rows { get; } = [];

    public ObservableCollection<string> Methods { get; } = [];

    /// <summary>Each service's total, in the list of the whole business.</summary>
    public ObservableCollection<ServiceSalesRow> ByService { get; } = [];

    [ObservableProperty]
    public partial bool HasServices { get; set; }

    /// <summary>The service whose Sales module this is; null = all sales.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(ShowHeading))]
    public partial BusinessArea? Area { get; set; }

    /// <summary>Inside a service the top bar and the tabs already say where this is.</summary>
    public bool ShowHeading => Area is null;

    public string Heading => AreaQuery.Heading(Area, Area is null ? "All sales" : "Sales");

    [ObservableProperty]
    public partial string DayText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotalText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var (day, area) = (_day, Area);
        var result = await RunAsync((sp, _) => sp.GetRequiredService<SalesQueries>().ListDayAsync(day, service: area));
        if (result is null)
        {
            return;
        }

        _day = result.Day;
        DayText = result.Day.ToString("ddd, MMM d, yyyy", System.Globalization.CultureInfo.CurrentCulture);
        TotalText = Numbers.Money(result.Total);
        Summary = (result.Count == 1 ? "1 sale" : $"{result.Count} sales")
                  + (result.Voided > 0 ? $" · voided {Numbers.Money(result.Voided)}" : string.Empty)
                  + (result.AllUsers ? " · all cashiers" : " · your sales");
        Methods.Clear();
        foreach (var m in result.ByMethod)
        {
            Methods.Add($"{m.MethodName}: {Numbers.Money(m.Amount)} ({m.Count})");
        }

        ByService.Clear();
        if (area is null && result.ByService.Count > 1)
        {
            foreach (var s in result.ByService)
            {
                ByService.Add(new ServiceSalesRow(s));
            }
        }

        HasServices = ByService.Count > 0;
        Rows.Clear();
        foreach (var r in result.Rows)
        {
            Rows.Add(new SaleRow(r) { ShowServices = HasServices });
        }

        if (Rows.Count == 0)
        {
            InfoMessage = "No sales on this day.";
        }
    }

    [RelayCommand]
    private Task PreviousDayAsync()
    {
        _day = _day?.AddDays(-1);
        return LoadAsync();
    }

    [RelayCommand]
    private Task NextDayAsync()
    {
        _day = _day?.AddDays(1);
        return LoadAsync();
    }

    [RelayCommand]
    private Task OpenServiceAsync(ServiceSalesRow row) => ServiceMenu.All.FirstOrDefault(s => s.Area == row.Sales.Service)?.Tool(ServiceTool.Sales) is { } tool
        && AppChrome.Current is { } chrome ? chrome.OpenAsync(tool.Route, null) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenAsync(SaleRow? row) => row is null
        ? Task.CompletedTask
        : navigator.GoToAsync(Routes.SaleDetails, new Dictionary<string, object> { [Routes.IdParameter] = row.Sale.Id });
}
