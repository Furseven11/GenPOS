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

    /// <summary>"Searching…" / "No item matches" under the box while suggestions are typed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuggestionNote))]
    public partial string SuggestionNote { get; set; } = string.Empty;

    public bool HasSuggestionNote => SuggestionNote.Length > 0;

    public bool HasResults => Results.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProduct), nameof(ProductTitle))]
    public partial ProductDetails? Product { get; set; }

    [ObservableProperty]
    public partial Option? SelectedUnit { get; set; }

    public bool HasProduct => Product is not null;

    public string ProductTitle => Product is { } p ? $"{p.Name} ({p.Sku})" : "No item chosen";

    /// <summary>Unit code by unit id for the chosen product.</summary>
    public string UnitCode(Guid unitId) => Product?.Units.FirstOrDefault(u => u.UnitId == unitId)?.UnitCode ?? "?";

    /// <param name="area">Items of other businesses are marked, because receiving one brings it into this business.</param>
    public void ShowResults(IReadOnlyList<ProductListItem> list, BusinessArea? area = null)
    {
        Results.Clear();
        foreach (var p in list.Where(p => p.IsActive))
        {
            Results.Add(new ListRow(p.Id, p.Name, $"{p.Sku} · {p.UnitCode}"
                + (area is { } a && (p.Areas & a) == 0 ? $" · from {string.Join(", ", BusinessAreas.Each(p.Areas).Select(BusinessAreas.Title))}" : string.Empty)));
        }

        OnPropertyChanged(nameof(HasResults));
    }

    /// <summary>Shows the product's units; picks <paramref name="unitId"/> (a scanned pack barcode) or the largest pack first.</summary>
    public void Choose(ProductDetails product, Guid? unitId = null)
    {
        Product = product;
        Results.Clear();
        OnPropertyChanged(nameof(HasResults));
        SuggestionNote = string.Empty;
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
        OnPropertyChanged(nameof(HasResults));
        SuggestionNote = string.Empty;
        SearchText = string.Empty;
    }

    public static bool IsStock(ProductDetails product) => product.Type == ProductType.Stock;
}

/// <summary>Screens that pick stock items: runs the picker's search, barcode lookup and choice.</summary>
public abstract partial class StockPickerViewModel(CommandRunner runner) : PageViewModel(runner)
{
    /// <summary>The business the screen was opened for: its items come first in every search.</summary>
    [ObservableProperty]
    public partial BusinessArea? Area { get; set; }

    private static async Task<List<ProductListItem>> SearchAsync(ProductLookup lookup, string text, int take, BusinessArea? area)
    {
        var list = (await lookup.SearchAsync(text, null, false, take, area: area)).ToList();
        if (area is { } a && list.Count < take)
        {
            var known = list.Select(p => p.Id).ToHashSet();
            list.AddRange((await lookup.SearchAsync(text, null, false, take, exceptArea: a)).Where(p => !known.Contains(p.Id)).Take(take - list.Count));
        }

        return list;
    }

    /// <summary>A scanned barcode chooses the item at once; other text lists matches.</summary>
    protected async Task FindAsync(StockProductPicker picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        var text = picker.SearchText.Trim();
        if (text.Length == 0)
        {
            return;
        }

        var area = Area;
        var found = await RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();
            var hit = text.Length >= 6 && !text.Contains(' ', StringComparison.Ordinal) ? await lookup.FindByBarcodeAsync(text) : null;
            return hit is null
                ? new Found(null, null, await SearchAsync(lookup, text, 50, area))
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

        picker.ShowResults(found.List, area);
        if (found.List.Count == 0)
        {
            ErrorMessage = "No item matches.";
        }
    }

    /// <summary>Shortest text that starts suggestions while typing.</summary>
    public const int SuggestFrom = 2;

    /// <summary>
    /// Suggestions while typing: matches by name, SKU or barcode, without choosing anything (a half-typed barcode could
    /// match another item). Enter or a scan still runs <see cref="FindAsync"/>, which picks an exact barcode at once.
    /// Does not set the screen's busy flag, so buttons stay usable while suggestions load.
    /// </summary>
    protected async Task SuggestAsync(StockProductPicker picker, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(picker);
        text = text.Trim();
        if (text.Length < SuggestFrom)
        {
            picker.ShowResults([]);
            picker.SuggestionNote = string.Empty;
            return;
        }

        var area = Area;
        picker.SuggestionNote = "Searching…";
        var (list, error) = await Runner.RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();
            var results = await SearchAsync(lookup, text, 20, area);
            if (text.Length >= 6 && !text.Contains(' ', StringComparison.Ordinal)
                && await lookup.FindByBarcodeAsync(text) is { } hit && results.All(r => r.Id != hit.ProductId))
            {
                // Name/SKU search does not look at barcodes; put the exact barcode match first.
                results.Insert(0, new ProductListItem(hit.ProductId, hit.Sku, hit.Name, hit.UnitCode, hit.Price, hit.IsActive, area ?? BusinessArea.All));
            }

            return (IReadOnlyList<ProductListItem>)results;
        });
        if (cancellationToken.IsCancellationRequested || picker.SearchText.Trim() != text)
        {
            return;
        }

        if (error is not null)
        {
            picker.SuggestionNote = error;
            return;
        }

        picker.ShowResults(list ?? [], area);
        picker.SuggestionNote = picker.HasResults ? string.Empty : "No item matches. Check the spelling, or press Enter to search again.";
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
        if (StockOnly && !StockProductPicker.IsStock(details))
        {
            ErrorMessage = $"{details.Name} is not a stock item, so it has no stock to count.";
            picker.Clear();
            return;
        }

        picker.Choose(details, unitId);
        OnChosen(picker);
    }

    /// <summary>False on screens that also take services and fees.</summary>
    protected virtual bool StockOnly => true;

    /// <summary>Called after an item was chosen.</summary>
    protected virtual void OnChosen(StockProductPicker picker)
    {
    }

    private sealed record Found(ProductDetails? Details, Guid? UnitId, IReadOnlyList<ProductListItem> List);
}
