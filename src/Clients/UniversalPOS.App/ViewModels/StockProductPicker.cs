using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Finds a stock item by name, SKU or scanned barcode and offers its units ("KG", "SACK (25 KG)").
/// Used by the stock document, open sack and count screens. The owning screen runs the lookups.
/// </summary>
public sealed partial class StockProductPicker : ObservableObject
{
    public ObservableCollection<ListRow> Results { get; } = [];

    public ObservableCollection<Option> Units { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProduct), nameof(ProductTitle))]
    public partial ProductDetails? Product { get; set; }

    [ObservableProperty]
    public partial Option? SelectedUnit { get; set; }

    public bool HasProduct => Product is not null;

    public string ProductTitle => Product is { } p ? $"{p.Name} ({p.Sku})" : "No item chosen";

    /// <summary>Unit code by unit id for the chosen product.</summary>
    public string UnitCode(Guid unitId) => Product?.Units.FirstOrDefault(u => u.UnitId == unitId)?.UnitCode ?? "?";

    public void ShowResults(IReadOnlyList<ProductListItem> list)
    {
        Results.Clear();
        foreach (var p in list.Where(p => p.IsActive))
        {
            Results.Add(new ListRow(p.Id, p.Name, $"{p.Sku} · {p.UnitCode}"));
        }
    }

    /// <summary>Shows the product's units; picks <paramref name="unitId"/> (a scanned pack barcode) or the largest pack first.</summary>
    public void Choose(ProductDetails product, Guid? unitId = null)
    {
        Product = product;
        Results.Clear();
        SearchText = string.Empty;
        Units.Clear();
        var baseCode = product.Units.FirstOrDefault(u => u.IsBase)?.UnitCode ?? "?";
        foreach (var u in product.Units.OrderByDescending(u => u.QuantityInBase))
        {
            Units.Add(new Option(u.UnitId, u.IsBase ? u.UnitCode : $"{u.UnitCode} ({Numbers.Quantity(u.QuantityInBase)} {baseCode})"));
        }

        SelectedUnit = Units.FirstOrDefault(u => u.Id == unitId) ?? Units.FirstOrDefault();
    }

    public void Clear()
    {
        Product = null;
        Units.Clear();
        SelectedUnit = null;
        Results.Clear();
        SearchText = string.Empty;
    }

    public static bool IsStock(ProductDetails product) => product.Type == ProductType.Stock;
}

/// <summary>Screens that pick stock items: runs the picker's search, barcode lookup and choice.</summary>
public abstract class StockPickerViewModel(CommandRunner runner) : PageViewModel(runner)
{
    /// <summary>A scanned barcode chooses the item at once; other text lists matches.</summary>
    protected async Task FindAsync(StockProductPicker picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        var text = picker.SearchText.Trim();
        if (text.Length == 0)
        {
            return;
        }

        var found = await RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();
            var hit = text.Length >= 6 && !text.Contains(' ', StringComparison.Ordinal) ? await lookup.FindByBarcodeAsync(text) : null;
            return hit is null
                ? new Found(null, null, await lookup.SearchAsync(text, null, false, 50))
                : new Found(await lookup.GetDetailsAsync(hit.ProductId), hit.UnitId, []);
        });
        if (found is null)
        {
            return;
        }

        if (found.Details is { } details)
        {
            Accept(picker, details, found.UnitId);
            return;
        }

        picker.ShowResults(found.List);
        if (found.List.Count == 0)
        {
            ErrorMessage = "No item matches.";
        }
    }

    protected async Task ChooseAsync(StockProductPicker picker, ListRow row)
    {
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(row);
        var details = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().GetDetailsAsync(row.Id));
        if (details is not null)
        {
            Accept(picker, details, null);
        }
    }

    private void Accept(StockProductPicker picker, ProductDetails details, Guid? unitId)
    {
        if (!StockProductPicker.IsStock(details))
        {
            ErrorMessage = $"{details.Name} is not a stock item, so it has no stock to count.";
            picker.Clear();
            return;
        }

        picker.Choose(details, unitId);
        OnChosen(picker);
    }

    /// <summary>Called after an item was chosen.</summary>
    protected virtual void OnChosen(StockProductPicker picker)
    {
    }

    private sealed record Found(ProductDetails? Details, Guid? UnitId, IReadOnlyList<ProductListItem> List);
}
