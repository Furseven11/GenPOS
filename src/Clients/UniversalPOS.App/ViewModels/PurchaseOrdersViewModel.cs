using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.App.ViewModels;

public sealed record PurchaseOrderListRow(PurchaseOrderRow Order)
{
    public string Title => $"{Order.Number} · {Order.SupplierName}";

    public string Detail => $"{PurchaseOrderText.Status(Order.Status)} · {Order.Lines} line(s) · expected {Numbers.Money(Order.ExpectedTotal)}"
                            + (Order.ExpectedOn is { } d ? $" · due {d:MMM d}" : string.Empty) + $" · {Order.CreatedAtLocal:MMM d}";
}

internal static class PurchaseOrderText
{
    public static string Status(PurchaseOrderStatus status) => status switch
    {
        PurchaseOrderStatus.Draft => "Draft",
        PurchaseOrderStatus.Ordered => "Ordered",
        PurchaseOrderStatus.PartlyReceived => "Partly received",
        PurchaseOrderStatus.Received => "Received",
        _ => "Cancelled",
    };
}

/// <summary>The store's purchase orders (open ones first) and "new order" for a chosen supplier.</summary>
public sealed partial class PurchaseOrdersViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<PurchaseOrderListRow> Rows { get; } = [];

    [ObservableProperty]
    public partial bool OpenOnly { get; set; } = true;

    partial void OnOpenOnlyChanged(bool value) => _ = LoadAsync();

    [RelayCommand]
    public async Task LoadAsync()
    {
        var open = OpenOnly;
        var list = await RunAsync((sp, _) => sp.GetRequiredService<PurchaseOrderHandler>().ListAsync(open));
        if (list is null)
        {
            return;
        }

        Rows.Clear();
        foreach (var o in list)
        {
            Rows.Add(new PurchaseOrderListRow(o));
        }

        InfoMessage = Rows.Count == 0 ? (open ? "No open purchase orders." : "No purchase orders yet.") : null;
    }

    [RelayCommand]
    private async Task NewAsync()
    {
        var suppliers = await RunAsync((sp, _) => sp.GetRequiredService<SupplierHandler>().SearchAsync(null, 50));
        if (suppliers is null)
        {
            return;
        }

        if (suppliers.Count == 0)
        {
            ErrorMessage = "Add a supplier first (Suppliers, Add supplier).";
            return;
        }

        var names = suppliers.Select(s => $"{s.Name} ({s.Code})").ToList();
        var chosen = await navigator.ChooseAsync("Order from", names);
        if (chosen is null)
        {
            return;
        }

        var supplier = suppliers[names.IndexOf(chosen)];
        await navigator.GoToAsync(Routes.PurchaseOrder, new Dictionary<string, object> { [Routes.SupplierParameter] = supplier.Id });
    }

    [RelayCommand]
    private Task OpenAsync(PurchaseOrderListRow? row) => row is null
        ? Task.CompletedTask
        : navigator.GoToAsync(Routes.PurchaseOrder, new Dictionary<string, object> { [Routes.IdParameter] = row.Order.Id });
}
