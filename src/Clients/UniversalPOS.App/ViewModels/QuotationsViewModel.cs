using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>Quotations of this store, or the ready-made packages of the business.</summary>
public sealed partial class QuotationsViewModel(CommandRunner runner, INavigator navigator) : RecordListViewModel(runner, navigator, Routes.Quotation)
{
    [ObservableProperty]
    public partial bool ShowPackages { get; set; }

    partial void OnShowPackagesChanged(bool value) => _ = LoadAsync();

    protected override async Task<IReadOnlyList<RecordRow>?> ReadAsync(string? text, bool openOnly)
    {
        var packages = ShowPackages;
        return (await RunAsync((sp, _) => sp.GetRequiredService<QuotationHandler>().ListAsync(packages, text, openOnly)))?.Select(q => new RecordRow(q.Id,
            $"{q.Title} · {Numbers.Money(q.Total)}",
            string.Join(" · ", new[]
            {
                q.Number, q.CustomerName, q.Items == 1 ? "1 item" : $"{q.Items} items", q.IsPackage ? null : q.StatusText, q.UpdatedLocal.ToString("MMM d, yyyy",
                    System.Globalization.CultureInfo.CurrentCulture),
            }.Where(x => !string.IsNullOrEmpty(x))))).ToList();
    }

    [RelayCommand]
    private Task NewQuotationAsync() => NewAsync(package: false);

    [RelayCommand]
    private Task NewPackageAsync() => NewAsync(package: true);

    private Task NewAsync(bool package) => Navigator.GoToAsync(Routes.Quotation, new Dictionary<string, object> { [Routes.TypeParameter] = package });
}
