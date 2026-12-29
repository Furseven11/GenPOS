using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Finds a stock item by name, SKU or scanned barcode and offers its units ("KG", "SACK (25 KG)").
/// Tapping a category lists its items, so nothing has to be typed. The owning screen runs the lookups;
/// <c>Controls/ItemPickerView</c> draws it.
/// </summary>
public sealed partial class StockProductPicker : ObservableObject
{
    /// <summary>Items listed at a time; "Show more" adds as many again.</summary>
    public const int Page = 20;

    private readonly StockPickerViewModel _owner;

    public StockProductPicker(StockPickerViewModel owner)
    {
        _owner = owner;
        Filter = new CategoryFilter(() => _owner.BrowseAsync(this, Page));
    }

    /// <summary>The categories of the service the screen was opened for.</summary>
    public CategoryFilter Filter { get; }

    /// <summary>How many items the list was asked to show.</summary>
    public int Take { get; internal set; } = Page;

    /// <summary>There are more items than shown.</summary>
    [ObservableProperty]
    public partial bool HasMore { get; set; }

    [RelayCommand]
    private Task LoadAsync() => _owner.LoadCategoriesAsync(this);

    [RelayCommand]
    private Task FindAsync() => _owner.FindAsync(this);

    [RelayCommand]
    private Task ChooseRowAsync(ListRow row) => _owner.ChooseAsync(this, row);

    [RelayCommand]
    private Task MoreAsync() => _owner.BrowseAsync(this, Take + Page);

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
        HasMore = false;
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
        HasMore = false;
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
        HasMore = false;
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

    /// <summary>Whose items and categories are offered first. Screens of one service answer with that service.</summary>
    protected virtual BusinessArea? ItemsOf => Area;

    private async Task<List<ProductListItem>> SearchAsync(ProductLookup lookup, string text, int take, Guid? category)
    {
        var (area, stockOnly) = (ItemsOf, StockOnly);
        var list = (await lookup.SearchAsync(text, category, false, take, area: area, stockOnly: stockOnly)).ToList();

        // Typed text also finds items of the other services, after its own; a category holds only this service's items.
        if (area is { } a && category is null && text.Length > 0 && list.Count < take)
        {
            var known = list.Select(p => p.Id).ToHashSet();
            list.AddRange((await lookup.SearchAsync(text, null, false, take, exceptArea: a, stockOnly: stockOnly))
                .Where(p => !known.Contains(p.Id)).Take(take - list.Count));
        }

        return list;
    }

    internal Task LoadCategoriesAsync(StockProductPicker picker) => picker.Filter.LoadAsync(Runner, ItemsOf, stockOnly: StockOnly);

    /// <summary>The items of the chosen category (or all), with the typed text when there is any.</summary>
    internal async Task BrowseAsync(StockProductPicker picker, int take)
    {
        var (text, category, area) = (picker.SearchText.Trim(), picker.Filter.SelectedId, ItemsOf);
        picker.Take = take;
        var list = await RunAsync((sp, _) => SearchAsync(sp.GetRequiredService<ProductLookup>(), text, take + 1, category));
        if (list is null)
        {
            return;
        }

        picker.ShowResults([.. list.Take(take)], area);
        picker.HasMore = list.Count > take;
        picker.SuggestionNote = list.Count == 0 ? "No item here." : string.Empty;
    }

    /// <summary>A scanned barcode chooses the item at once; other text lists matches.</summary>
    protected internal async Task FindAsync(StockProductPicker picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        var text = picker.SearchText.Trim();
        if (text.Length == 0)
        {
            return;
        }

        var (area, category) = (ItemsOf, picker.Filter.SelectedId);
        var found = await RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();
            var hit = text.Length >= 6 && !text.Contains(' ', StringComparison.Ordinal) ? await lookup.FindByBarcodeAsync(text) : null;
            return hit is null
                ? new Found(null, null, await SearchAsync(lookup, text, 50, category))
                : new Found(await lookup.GetDetailsAsync(hit.ProductId, service: area), hit.UnitId, []);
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

        var (area, category) = (ItemsOf, picker.Filter.SelectedId);
        picker.SuggestionNote = "Searching…";
        var (list, error) = await Runner.RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();
            var results = await SearchAsync(lookup, text, StockProductPicker.Page, category);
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

    protected internal async Task ChooseAsync(StockProductPicker picker, ListRow row)
    {
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(row);
        var details = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().GetDetailsAsync(row.Id, service: ItemsOf));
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
