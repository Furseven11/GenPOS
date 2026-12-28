using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>Stock on hand at this store: search, category, low/out filter, totals.</summary>
public sealed partial class StockViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    private static readonly Option[] FilterOptions =
    [
        new(new Guid("00000000-0000-0000-0000-000000000001"), "All stock items"),
        new(new Guid("00000000-0000-0000-0000-000000000002"), "Low stock"),
        new(new Guid("00000000-0000-0000-0000-000000000003"), "Out of stock"),
        new(new Guid("00000000-0000-0000-0000-000000000004"), "Low or out (to reorder)"),
    ];

    private bool _ready;

    public ObservableCollection<ListRow> Items { get; } = [];

    public ObservableCollection<Option> Categories { get; } = [];

    public ObservableCollection<Option> Filters { get; } = new(FilterOptions);

    /// <summary>The business this screen was opened for; null lists the whole store.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading))]
    public partial BusinessArea? Area { get; set; }

    public string Heading => AreaQuery.Heading(Area, "Stock on hand");

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Option? SelectedCategory { get; set; }

    [ObservableProperty]
    public partial Option? SelectedFilter { get; set; } = FilterOptions[0];

    [ObservableProperty]
    public partial ListRow? SelectedItem { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    /// <summary>"Stock updated 10:32 PM", on a device that is linked to the cloud account.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFreshText))]
    public partial string FreshText { get; set; } = string.Empty;

    public bool HasFreshText => FreshText.Length > 0;

    [ObservableProperty]
    public partial bool CanReceive { get; set; }

    [ObservableProperty]
    public partial bool CanAdjust { get; set; }

    [ObservableProperty]
    public partial bool CanUseDocuments { get; set; }

    public async Task LoadAsync()
    {
        var current = session.Current;
        CanReceive = current?.Has(Permissions.InventoryReceive) == true;
        CanAdjust = current?.Has(Permissions.InventoryAdjust) == true;
        CanUseDocuments = CanReceive || CanAdjust || current?.Has(Permissions.InventoryCount) == true;
        if (!_ready)
        {
            var categories = await RunAsync((sp, _) => sp.GetRequiredService<CatalogSetupHandler>().ListCategoriesAsync());
            Categories.Clear();
            Categories.Add(Option.None("All categories"));
            foreach (var c in categories?.Where(c => c.IsActive) ?? [])
            {
                Categories.Add(new Option(c.Id, c.Path));
            }

            SelectedCategory = Categories[0];
            _ready = true;
        }

        await SearchAsync();
    }

    partial void OnSelectedCategoryChanged(Option? value)
    {
        if (_ready)
        {
            _ = SearchAsync();
        }
    }

    partial void OnSelectedFilterChanged(Option? value)
    {
        if (_ready)
        {
            _ = SearchAsync();
        }
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        SelectedItem = null;
        var text = SearchText.Trim();
        var category = SelectedCategory?.IdOrNull;
        var area = Area;
        var filter = (StockFilter)Math.Max(0, Array.IndexOf(FilterOptions, SelectedFilter ?? FilterOptions[0]));
        var result = await RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().ListStockAsync(text, category, filter, area: area));
        if (result is null)
        {
            return;
        }

        var rows = new List<ListRow>();
        foreach (var r in result.Rows)
        {
            var status = r.Status switch
            {
                StockStatus.Out => " · OUT",
                StockStatus.Low => " · LOW",
                _ => string.Empty,
            };
            var value = r.Value is { } v ? $" · {Numbers.Money(v)}" : string.Empty;
            rows.Add(new ListRow(r.ProductId, r.Name, $"{r.Sku} · {r.OnHandText}{status}{value}"));
        }

        Show(rows);
        var parts = new List<string> { $"{result.Rows.Count}{(result.Truncated ? "+" : string.Empty)} item(s)" };
        if (result.LowCount > 0)
        {
            parts.Add($"{result.LowCount} low");
        }

        if (result.OutCount > 0)
        {
            parts.Add($"{result.OutCount} out");
        }

        if (result.TotalValue is { } total)
        {
            parts.Add($"stock value {Numbers.Money(total)}");
        }

        Summary = string.Join(" · ", parts) + (result.Truncated ? ". Showing the first 500; type to narrow the list." : string.Empty);
        if (await RunAsync((sp, _) => sp.GetRequiredService<StockFreshnessHandler>().GetAsync()) is { } fresh)
        {
            FreshText = Fresh(fresh);
        }
    }

    public static string Fresh(StockFreshness fresh) => !fresh.IsLinked ? string.Empty
        : fresh.UpdatedAt is not { } at ? "Stock of the store's other tills has not been downloaded yet."
        : at.ToLocalTime() is var local && local.Date == DateTime.Today ? $"Stock updated {local:t}" : $"Stock updated {local:g}";

    /// <summary>Another till sold or received something while this list is open.</summary>
    public Task RefreshAsync() => _ready && IsNotBusy ? SearchAsync() : Task.CompletedTask;

    /// <summary>The same items in the same order only get their new numbers, so the list stays where it was scrolled to.</summary>
    private void Show(List<ListRow> rows)
    {
        if (!Items.Select(i => i.Id).SequenceEqual(rows.Select(r => r.Id)))
        {
            Items.Clear();
            rows.ForEach(Items.Add);
            return;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (Items[i] != rows[i])
            {
                Items[i] = rows[i];
            }
        }
    }

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedItem is { } row)
        {
            SelectedItem = null;
            await navigator.GoToAsync(Routes.StockItem, new Dictionary<string, object> { [Routes.IdParameter] = row.Id });
        }
    }

    [RelayCommand]
    private Task DocumentsAsync() => navigator.GoToAsync(Routes.StockDocuments, AreaQuery.With(Area));

    [RelayCommand]
    private Task ReceiveAsync() => navigator.GoToAsync(Routes.StockDocument,
        AreaQuery.With(Area, (Routes.TypeParameter, StockDocumentType.Delivery)));

    [RelayCommand]
    private Task OpenSackAsync() => navigator.GoToAsync(Routes.OpenSack);
}
