using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Reports;

namespace UniversalPOS.App.ViewModels;

/// <summary>The owner's dashboard: sales, profit (Owner and Admin only), expenses, stock, utang and payables for a period.</summary>
public sealed partial class DashboardViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    internal static readonly (string Title, ReportPeriod Period)[] PeriodOptions =
    [
        ("Today", ReportPeriod.Today), ("Yesterday", ReportPeriod.Yesterday), ("Last 7 days", ReportPeriod.Last7Days),
        ("Last 30 days", ReportPeriod.Last30Days), ("This month", ReportPeriod.ThisMonth),
    ];

    public IReadOnlyList<string> Periods { get; } = PeriodOptions.Select(p => p.Title).ToList();

    public ObservableCollection<string> TopProducts { get; } = [];

    public ObservableCollection<string> Days { get; } = [];

    [ObservableProperty]
    public partial string SelectedPeriod { get; set; } = "Today";

    partial void OnSelectedPeriodChanged(string value) => _ = LoadAsync();

    [ObservableProperty]
    public partial string SalesText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfit))]
    public partial string? ProfitText { get; set; }

    public bool HasProfit => ProfitText is not null;

    [ObservableProperty]
    public partial string ExpensesText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MoneyText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StockText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MethodsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DebtorsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TopExpensesText { get; set; } = string.Empty;

    [RelayCommand]
    public async Task LoadAsync()
    {
        var period = PeriodOptions.FirstOrDefault(p => p.Title == SelectedPeriod).Period;
        var d = await RunAsync(async (sp, approvalId) =>
        {
            var reports = sp.GetRequiredService<ReportsHandler>();
            var (from, to) = await reports.ResolveAsync(period == 0 ? ReportPeriod.Today : period);
            return await reports.DashboardAsync(from, to, approvalId);
        });
        if (d is null)
        {
            return;
        }

        SalesText = $"Sales {Numbers.Money(d.SalesWithVat)} ({d.SalesCount} sales) · without VAT {Numbers.Money(d.NetSales)}";
        ProfitText = d.ShowsProfit
            ? $"Gross profit {Numbers.Money(d.GrossProfit)} ({d.GrossMarginPercent:0.0}%) · cost of goods {Numbers.Money(d.Cogs)}\n"
              + $"Net profit after expenses {Numbers.Money(d.NetProfit)} · stock value at cost {Numbers.Money(d.InventoryValue)}"
            : null;
        ExpensesText = $"Expenses {Numbers.Money(d.Expenses)}";
        MoneyText = $"Customers owe us (utang) {Numbers.Money(d.Receivables)} · we owe suppliers {Numbers.Money(d.Payables)}"
                    + (d.PayablesOverdue > 0 ? $" (overdue {Numbers.Money(d.PayablesOverdue)})" : string.Empty);
        StockText = $"Low stock {d.LowStock} · out of stock {d.OutOfStock}";
        MethodsText = d.Methods.Count == 0 ? "No payments yet." : string.Join(" · ", d.Methods.Select(m => $"{m.Name} {Numbers.Money(m.Amount)}"));
        DebtorsText = d.TopDebtors.Count == 0 ? string.Empty : "Top utang: " + string.Join(" · ", d.TopDebtors.Select(t => $"{t.Name} {Numbers.Money(t.Balance)}"));
        TopExpensesText = d.TopExpenses.Count == 0 ? string.Empty : "Top expenses: " + string.Join(" · ", d.TopExpenses.Select(e => $"{e.Name} {Numbers.Money(e.Amount)}"));
        TopProducts.Clear();
        foreach (var p in d.TopProducts)
        {
            TopProducts.Add($"{p.Name} · {Numbers.Quantity(p.Quantity)} sold · {Numbers.Money(p.Sales)}" + (p.Profit is { } pr ? $" · profit {Numbers.Money(pr)}" : string.Empty));
        }

        Days.Clear();
        if (d.Days.Count > 1)
        {
            foreach (var day in d.Days)
            {
                Days.Add($"{day.Day:ddd MMM d} · {Numbers.Money(day.Sales)}" + (day.Profit is { } pr ? $" · profit {Numbers.Money(pr)}" : string.Empty));
            }
        }
    }

    [RelayCommand]
    private Task ReportsAsync() => navigator.GoToAsync(Routes.Reports);
}
