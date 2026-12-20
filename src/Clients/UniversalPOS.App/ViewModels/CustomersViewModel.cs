using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Customers;
using UniversalPOS.Domain.Customers;

namespace UniversalPOS.App.ViewModels;

public sealed record CustomerRow(CustomerListRow Customer)
{
    public string Title => $"{Customer.Name} ({Customer.Code})" + Customer.Status switch
    {
        CustomerStatus.Blocked => " · BLOCKED",
        CustomerStatus.Inactive => " · inactive",
        _ => string.Empty,
    };

    public string BalanceText => Customer.Balance < 0 ? $"advance {Numbers.Money(-Customer.Balance)}" : Numbers.Money(Customer.Balance);

    public string Detail => $"limit {Numbers.Money(Customer.CreditLimit)} · can charge {Numbers.Money(Customer.Available)}"
                            + (Customer.Phone is null ? string.Empty : $" · {Customer.Phone}")
                            + (Customer.LastPaymentAt is { } paid ? $" · last paid {paid.ToLocalTime():MMM d}" : string.Empty);
}

/// <summary>Customers with balances, total utang by age, top debtors, add and CSV import.</summary>
public sealed partial class CustomersViewModel(CommandRunner runner, INavigator navigator, IFileExchange files) : PageViewModel(runner)
{
    public ObservableCollection<CustomerRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool OwingOnly { get; set; }

    [ObservableProperty]
    public partial bool ShowInactive { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AgingText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TopDebtorsText { get; set; } = string.Empty;

    partial void OnOwingOnlyChanged(bool value) => _ = LoadAsync();

    partial void OnShowInactiveChanged(bool value) => _ = LoadAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        var text = SearchText;
        var owing = OwingOnly;
        var inactive = ShowInactive;
        var result = await RunAsync(async (sp, _) =>
        {
            var handler = sp.GetRequiredService<CustomerHandler>();
            return (await handler.ListAsync(text, owing, inactive), await handler.SummaryAsync(5));
        });
        if (result.Item1 is null)
        {
            return;
        }

        var s = result.Item2;
        Summary = $"Utang {Numbers.Money(s.TotalOwed)} · {s.CustomersOwing} customers owe"
                  + (s.TotalAdvance > 0 ? $" · advances {Numbers.Money(s.TotalAdvance)}" : string.Empty);
        AgingText = $"Current {Numbers.Money(s.Aging.Current)} · 1–30 days {Numbers.Money(s.Aging.Days1To30)} · 31–60 {Numbers.Money(s.Aging.Days31To60)}"
                    + $" · 61–90 {Numbers.Money(s.Aging.Days61To90)} · over 90 {Numbers.Money(s.Aging.Over90)}";
        TopDebtorsText = s.TopDebtors.Count == 0
            ? string.Empty
            : "Top debtors: " + string.Join(" · ", s.TopDebtors.Select(d => $"{d.Name} {Numbers.Money(d.Balance)}"));
        Rows.Clear();
        foreach (var r in result.Item1)
        {
            Rows.Add(new CustomerRow(r));
        }

        if (Rows.Count == 0)
        {
            InfoMessage = string.IsNullOrWhiteSpace(text) && !owing ? "No customers yet. Tap Add customer." : "No customer matches.";
        }
    }

    [RelayCommand]
    private Task AddAsync() => navigator.GoToAsync(Routes.CustomerEdit);

    [RelayCommand]
    private Task OpenAsync(CustomerRow? row) => row is null
        ? Task.CompletedTask
        : navigator.GoToAsync(Routes.Customer, new Dictionary<string, object> { [Routes.IdParameter] = row.Customer.Id });

    [RelayCommand]
    private async Task ImportAsync()
    {
        var picked = await RunAsync((_, _) => files.PickTextFileAsync());
        if (picked is not { } file)
        {
            return;
        }

        var preview = await RunAsync((sp, _) => sp.GetRequiredService<CustomerCsvImporter>().PreviewAsync(file.Text));
        if (preview is null)
        {
            return;
        }

        if (preview.HasErrors)
        {
            ErrorMessage = "Nothing was imported. Fix these lines and try again:\n"
                           + string.Join('\n', preview.Errors.Take(20).Select(e => $"Line {e.Line}{(e.Code is null ? "" : $" ({e.Code})")}: {e.Message}"));
            return;
        }

        if (!await navigator.ConfirmAsync("Import customers",
                $"{file.FileName}: {preview.Added} new, {preview.Updated} updated, {preview.OpeningBalances} opening balances. Import now?", "Import",
                "Cancel"))
        {
            return;
        }

        var text = file.Text;
        var done = await RunAsync((sp, approvalId) => sp.GetRequiredService<CustomerCsvImporter>().ImportAsync(text, approvalId));
        if (done is { HasErrors: false })
        {
            await LoadAsync();
            Notify.Show(NoticeKind.Success, $"Imported: {done.Added} new, {done.Updated} updated, {done.OpeningBalances} opening balances.");
        }
        else if (done is not null)
        {
            ErrorMessage = string.Join('\n', done.Errors.Take(20).Select(e => $"Line {e.Line}: {e.Message}"));
        }
    }
}
