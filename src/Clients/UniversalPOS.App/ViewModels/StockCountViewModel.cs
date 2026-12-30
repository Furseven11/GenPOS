using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.App.ViewModels;

/// <summary>One item on a count sheet; <see cref="Counted"/> is typed in the base unit.</summary>
public sealed partial class CountLineRow(Guid productId, string name, string detail, string unitCode, decimal? expected, decimal? counted)
    : ObservableObject
{
    public Guid ProductId { get; } = productId;

    public string Name { get; } = name;

    public string Detail { get; } = detail;

    public string UnitCode { get; } = unitCode;

    public decimal? Expected { get; } = expected;

    public decimal? SavedCounted { get; set; } = counted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Difference))]
    public partial string Counted { get; set; } = counted is { } c ? Numbers.Quantity(c) : string.Empty;

    public string Difference =>
        Expected is { } e && Numbers.TryParse(Counted, out var c) && c != e
            ? (c > e ? "+" : "−") + Numbers.Quantity(Math.Abs(c - e)) + " " + UnitCode
            : string.Empty;
}

/// <summary>
/// Count sheet: type what is on the shelf (in the base unit), item by item; the counts are saved as you go.
/// Posting writes only the differences. A blind count hides the expected quantities from staff.
/// </summary>
public sealed partial class StockCountViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    private readonly List<CountLineRow> _all = [];
    private Guid _documentId;

    /// <summary>The items of the chosen category; null = all.</summary>
    private IReadOnlySet<Guid>? _inCategory;

    public ObservableCollection<CountLineRow> Lines { get; } = [];

    /// <summary>The service that is counted; null = the whole branch.</summary>
    public UniversalPOS.Domain.Catalog.BusinessArea? Area { get; set; }

    /// <summary>Shows one category of the sheet at a time, so two people can count different shelves.</summary>
    public CategoryFilter Categories => field ??= new(async () =>
    {
        _inCategory = await Categories.ItemsAsync(Runner);
        ApplyFilter();
    });

    [ObservableProperty]
    public partial string Heading { get; set; } = "Stock count";

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Progress { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraft))]
    public partial StockDocumentStatus Status { get; set; } = StockDocumentStatus.Draft;

    public bool IsDraft => Status == StockDocumentStatus.Draft;

    public async Task LoadAsync(Guid documentId)
    {
        _documentId = documentId;
        var d = await RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().GetDocumentAsync(documentId));
        if (d is null)
        {
            return;
        }

        Status = d.Status;
        Heading = (d.Number is { } n ? $"Stock count {n}" : "Stock count (draft)") + (d.BlindCount ? " · blind" : string.Empty);
        _all.Clear();
        foreach (var l in d.Lines)
        {
            var expected = l.Expected is { } e ? $" · expected {Numbers.Quantity(e)} {l.BaseUnitCode}" : string.Empty;
            _all.Add(new CountLineRow(l.ProductId, l.Name, l.Sku + expected, l.BaseUnitCode, l.Expected, l.Counted));
        }

        await Categories.LoadAsync(Runner, Area, stockOnly: true);
        ApplyFilter();
    }

    partial void OnFilterChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var words = (Filter ?? string.Empty).Trim();
        Lines.Clear();
        foreach (var l in _all.Where(l => _inCategory?.Contains(l.ProductId) != false && (words.Length == 0
                                         || l.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase)
                                         || l.Detail.Contains(words, StringComparison.CurrentCultureIgnoreCase))))
        {
            Lines.Add(l);
        }

        UpdateProgress();
    }

    private void UpdateProgress() => Progress = $"{_all.Count(l => l.SavedCounted is not null)} of {_all.Count} counted";

    /// <summary>Saves one line's count (when the entry loses focus or Enter is pressed).</summary>
    [RelayCommand]
    private async Task SaveLineAsync(CountLineRow row)
    {
        if (!IsDraft)
        {
            return;
        }

        decimal? counted = null;
        if (!string.IsNullOrWhiteSpace(row.Counted))
        {
            if (!Numbers.TryParse(row.Counted, out var c) || c < 0)
            {
                ErrorMessage = $"{row.Name}: type a number (0 or more).";
                return;
            }

            counted = c;
        }

        if (counted == row.SavedCounted)
        {
            return;
        }

        var id = _documentId;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<InventoryHandler>()
                .SetCountedAsync(new SetCountedCommand(id, row.ProductId, counted, approvalId))))
        {
            row.SavedCounted = counted;
            UpdateProgress();
        }
    }

    /// <summary>A scanned barcode jumps to the item's line.</summary>
    [RelayCommand]
    private async Task FindAsync()
    {
        var text = Filter.Trim();
        if (text.Length < 6 || text.Contains(' ', StringComparison.Ordinal))
        {
            return;
        }

        var hit = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().FindByBarcodeAsync(text, anywhere: true));
        if (hit is not null && _all.FirstOrDefault(l => l.ProductId == hit.ProductId) is { } line)
        {
            Filter = line.Name;
        }
    }

    [RelayCommand]
    private async Task PostAsync()
    {
        // Save what was typed but not yet saved (Enter saves a line as you go).
        foreach (var row in _all.ToList())
        {
            await SaveLineAsync(row);
            if (HasError)
            {
                return;
            }
        }

        var uncounted = _all.Count(l => l.SavedCounted is null);
        var message = uncounted > 0
            ? $"{uncounted} item(s) are not counted and stay as they are. Post the differences of the counted items?"
            : "Post the differences? Stock is set to what you counted.";
        if (!await navigator.ConfirmAsync("Post count", message, "Post", "Cancel"))
        {
            return;
        }

        var id = _documentId;
        var number = await RunAsync((sp, approvalId) =>
            sp.GetRequiredService<InventoryHandler>().PostAsync(new PostStockDocumentCommand(id, approvalId)));
        if (number is not null)
        {
            await LoadAsync(id);
            Notify.Show(NoticeKind.Success, $"Posted as {number}. Stock is updated.");
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!await navigator.ConfirmAsync("Delete count", "Delete this count and what was typed?", "Delete", "Keep"))
        {
            return;
        }

        var id = _documentId;
        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<InventoryHandler>().DeleteDraftAsync(new DeleteStockDraftCommand(id, approvalId))))
        {
            await navigator.BackAsync();
        }
    }
}
