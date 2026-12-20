using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.App.ViewModels;

public sealed record SupplierRow(SupplierListRow Supplier)
{
    public string Title => $"{Supplier.Name} ({Supplier.Code})" + (Supplier.Status == SupplierStatus.Inactive ? " · inactive" : string.Empty);

    public string BalanceText => Supplier.Balance < 0 ? $"credit {Numbers.Money(-Supplier.Balance)}" : Numbers.Money(Supplier.Balance);

    public string Detail => (Supplier.TermsDays is { } d ? $"{d} days terms" : "pay on delivery")
                            + (Supplier.Overdue > 0 ? $" · OVERDUE {Numbers.Money(Supplier.Overdue)}" : string.Empty)
                            + (Supplier.DueSoon > 0 ? $" · due in 7 days {Numbers.Money(Supplier.DueSoon)}" : string.Empty)
                            + (Supplier.Phone is null ? string.Empty : $" · {Supplier.Phone}")
                            + (Supplier.LastDeliveryAt is { } at ? $" · last delivery {at:MMM d}" : string.Empty);
}

/// <summary>Suppliers with what the store owes them (overdue first), add, CSV import and export, purchase orders.</summary>
public sealed partial class SuppliersViewModel(CommandRunner runner, INavigator navigator, IFileExchange files) : PageViewModel(runner)
{
    public ObservableCollection<SupplierRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool OwingOnly { get; set; }

    [ObservableProperty]
    public partial bool ShowInactive { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    partial void OnOwingOnlyChanged(bool value) => _ = LoadAsync();

    partial void OnShowInactiveChanged(bool value) => _ = LoadAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        var (text, owing, inactive) = (SearchText, OwingOnly, ShowInactive);
        var result = await RunAsync(async (sp, _) =>
        {
            var handler = sp.GetRequiredService<SupplierHandler>();
            return (await handler.ListAsync(text, owing, inactive), await handler.SummaryAsync());
        });
        if (result.Item1 is null)
        {
            return;
        }

        var s = result.Item2;
        Summary = $"We owe {Numbers.Money(s.TotalOwed)} to {s.SuppliersOwed} suppliers"
                  + (s.Overdue > 0 ? $" · overdue {Numbers.Money(s.Overdue)}" : string.Empty)
                  + (s.DueSoon > 0 ? $" · due in 7 days {Numbers.Money(s.DueSoon)}" : string.Empty);
        Rows.Clear();
        foreach (var r in result.Item1)
        {
            Rows.Add(new SupplierRow(r));
        }

        if (Rows.Count == 0)
        {
            InfoMessage = string.IsNullOrWhiteSpace(text) && !owing ? "No suppliers yet. Tap Add supplier." : "No supplier matches.";
        }
    }

    [RelayCommand]
    private Task AddAsync() => navigator.GoToAsync(Routes.SupplierEdit);

    [RelayCommand]
    private Task OrdersAsync() => navigator.GoToAsync(Routes.PurchaseOrders);

    [RelayCommand]
    private Task OpenAsync(SupplierRow? row) => row is null
        ? Task.CompletedTask
        : navigator.GoToAsync(Routes.Supplier, new Dictionary<string, object> { [Routes.IdParameter] = row.Supplier.Id });

    [RelayCommand]
    private async Task ExportAsync()
    {
        var file = await RunAsync((sp, _) => sp.GetRequiredService<SupplierHandler>().ExportCsvAsync());
        if (file is null)
        {
            return;
        }

        var saved = await RunAsync((_, _) => files.SaveTextFileAsync(file.FileName, file.Content));
        if (saved is not null)
        {
            InfoMessage = $"Saved {file.Count} suppliers to {saved}.";
        }
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        var picked = await RunAsync((_, _) => files.PickTextFileAsync());
        if (picked is not { } file
            || !await navigator.ConfirmAsync("Import suppliers", $"Import {file.FileName}? Existing codes are updated; nothing is imported if a line is wrong.",
                "Import", "Cancel"))
        {
            return;
        }

        var text = file.Text;
        var count = await RunAsync((sp, approvalId) => sp.GetRequiredService<SupplierHandler>().ImportCsvAsync(text, approvalId));
        if (count > 0)
        {
            await LoadAsync();
            Notify.Show(NoticeKind.Success, $"Imported {count} suppliers.");
        }
    }
}
