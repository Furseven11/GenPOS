using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Inventory;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Open a sack or repack: take stock out of one item and put it into another (e.g. 1 SACK of rice → 25 KG loose rice).
/// The cost moves with the stock. For rice kept as one item (KG with a SACK pack size) no conversion is needed.
/// </summary>
public sealed partial class OpenSackViewModel(CommandRunner runner, INavigator navigator) : StockPickerViewModel(runner)
{
    public StockProductPicker From { get; } = new();

    public StockProductPicker To { get; } = new();

    [ObservableProperty]
    public partial string FromQuantity { get; set; } = "1";

    [ObservableProperty]
    public partial string ToQuantity { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    [RelayCommand]
    private Task ChooseFromAsync(ListRow row) => ChooseAsync(From, row);

    [RelayCommand]
    private Task ChooseToAsync(ListRow row) => ChooseAsync(To, row);

    [RelayCommand]
    private Task FindFromAsync() => FindAsync(From);

    [RelayCommand]
    private Task FindToAsync() => FindAsync(To);

    protected override void OnChosen(StockProductPicker picker)
    {
        // Suggest the "to" quantity: one pack of the source in the target's base unit (1 SACK of 25 KG → 25).
        if (From.Product is { } from && To.Product is { } to && From.SelectedUnit is { } fromUnit && string.IsNullOrEmpty(ToQuantity)
            && Numbers.TryParse(FromQuantity, out var qty))
        {
            var perUnit = from.Units.FirstOrDefault(u => u.UnitId == fromUnit.Id)?.QuantityInBase ?? 1m;
            var fromBase = from.Units.FirstOrDefault(u => u.IsBase)?.UnitCode;
            var toBase = to.Units.FirstOrDefault(u => u.IsBase);
            if (fromBase is not null && toBase is not null && fromBase == toBase.UnitCode)
            {
                ToQuantity = Numbers.Quantity(qty * perUnit);
                To.SelectedUnit = To.Units.FirstOrDefault(u => u.Id == toBase.UnitId) ?? To.SelectedUnit;
            }
        }

    }

    [RelayCommand]
    private async Task PostAsync()
    {
        ErrorMessage = null;
        if (From.Product is not { } from || From.SelectedUnit is not { } fromUnit || To.Product is not { } to || To.SelectedUnit is not { } toUnit)
        {
            ErrorMessage = "Choose the item to open and the item it becomes.";
            return;
        }

        if (!Numbers.TryParse(FromQuantity, out var fromQty) || fromQty <= 0 || !Numbers.TryParse(ToQuantity, out var toQty) || toQty <= 0)
        {
            ErrorMessage = "Type both quantities (more than zero).";
            return;
        }

        var notes = Notes;
        var number = await RunAsync((sp, approvalId) => sp.GetRequiredService<InventoryHandler>().ConvertAsync(
            new ConvertStockCommand(from.Id, fromUnit.Id, fromQty, to.Id, toUnit.Id, toQty, notes, approvalId)));
        if (number is null)
        {
            return;
        }

        await navigator.AlertAsync("Done", $"Posted as {number}: {Numbers.Quantity(fromQty)} {From.UnitCode(fromUnit.Id)} of {from.Name} → "
                                           + $"{Numbers.Quantity(toQty)} {To.UnitCode(toUnit.Id)} of {to.Name}.");
        From.Clear();
        To.Clear();
        FromQuantity = "1";
        ToQuantity = string.Empty;
        Notes = string.Empty;
    }
}
