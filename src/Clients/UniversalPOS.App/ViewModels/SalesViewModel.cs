using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.App.ViewModels;

public sealed record SaleRow(SaleListRow Sale)
{
    public string Title => $"{Sale.Number} · {Numbers.Money(Sale.Total)}{(Sale.IsVoided ? " · VOIDED" : string.Empty)}";

    public string Detail => $"{Sale.OccurredAt:h:mm tt} · {Sale.Payment} · {Sale.LineCount} lines · {Sale.CashierName}";
}

/// <summary>The day's sales of this store (own sales only without sales.view_all) with totals by payment method.</summary>
public sealed partial class SalesViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private DateOnly? _day;

    public ObservableCollection<SaleRow> Rows { get; } = [];

    public ObservableCollection<string> Methods { get; } = [];

    [ObservableProperty]
    public partial string DayText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var day = _day;
        var result = await RunAsync((sp, _) => sp.GetRequiredService<SalesQueries>().ListDayAsync(day));
        if (result is null)
        {
            return;
        }

        _day = result.Day;
        DayText = result.Day.ToString("dddd, MMM d, yyyy", System.Globalization.CultureInfo.CurrentCulture);
        Summary = $"{result.Count} sales · {Numbers.Money(result.Total)}"
                  + (result.Voided > 0 ? $" · voided {Numbers.Money(result.Voided)}" : string.Empty)
                  + (result.AllUsers ? " · all cashiers" : " · your sales");
        Methods.Clear();
        foreach (var m in result.ByMethod)
        {
            Methods.Add($"{m.MethodName}: {Numbers.Money(m.Amount)} ({m.Count})");
        }

        Rows.Clear();
        foreach (var r in result.Rows)
        {
            Rows.Add(new SaleRow(r));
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
    private Task OpenAsync(SaleRow? row) => row is null
        ? Task.CompletedTask
        : navigator.GoToAsync(Routes.SaleDetails, new Dictionary<string, object> { [Routes.IdParameter] = row.Sale.Id });
}
