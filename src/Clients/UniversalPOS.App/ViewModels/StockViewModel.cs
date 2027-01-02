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

/// <summary>One item of the stock list.</summary>
public sealed record StockListRow(Guid Id, string Title, string Detail, string OnHand, string Flag, bool CanAdd, string Others = "")
{
    /// <summary>"In other services: Store 36 PC".</summary>
    public bool HasOthers => Others.Length > 0;

    public bool IsFlagged => Flag.Length > 0;
}

/// <summary>Stock on hand at this branch: search, category, low/out filter, totals.</summary>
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
    private bool _clearing;

    public ObservableCollection<StockListRow> Items { get; } = [];

    /// <summary>The categories this service uses.</summary>
    public CategoryFilter Categories => field ??= new(SearchAsync);

    public ObservableCollection<Option> Filters { get; } = new(FilterOptions);

    /// <summary>The same as buttons, in the filter panel of a phone.</summary>
    public ObservableCollection<ChipRow> Statuses { get; } = [.. FilterOptions.Select((o, i) => new ChipRow(o.Id, i == 3 ? "Low or out" : o.Title, i == 0))];

    /// <summary>The filter panel covers the list (phones and the Z108).</summary>
    [ObservableProperty]
    public partial bool FilterOpen { get; set; }

    /// <summary>"Showing: Low stock, Drinks"; blank when nothing is filtered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiltered))]
    public partial string FilterText { get; set; } = string.Empty;

    public bool IsFiltered => FilterText.Length > 0;

    /// <summary>On the button that closes the panel: "Show 12 items".</summary>
    [ObservableProperty]
    public partial string ShowText { get; set; } = "Show items";

    /// <summary>The business this screen was opened for; null lists the whole branch.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(ShowHeading), nameof(ShowOpenSack), nameof(ShowSerials), nameof(ShowReceive))]
    public partial BusinessArea? Area { get; set; }

    /// <summary>Inside a service the top bar and the tabs already say where this is.</summary>
    public bool ShowHeading => Area is null;

    public bool ShowOpenSack => CanAdjust && Area is (null or BusinessArea.Store);

    public bool ShowSerials => Area == BusinessArea.Gadgets;

    public string Heading => AreaQuery.Heading(Area, "Stock on hand");

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Option? SelectedFilter { get; set; } = FilterOptions[0];

    [ObservableProperty]
    public partial StockListRow? SelectedItem { get; set; }

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    /// <summary>"Stock updated 10:32 PM", on a device that is linked to the cloud account.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFreshText))]
    public partial string FreshText { get; set; } = string.Empty;

    public bool HasFreshText => FreshText.Length > 0;

    /// <summary>Inside a service, Receive is a module of its own.</summary>
    public bool ShowReceive => CanReceive && Area is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowReceive))]
    public partial bool CanReceive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpenSack))]
    public partial bool CanAdjust { get; set; }

    [ObservableProperty]
    public partial bool CanCount { get; set; }

    /// <summary>The business has another branch to send stock to.</summary>
    [ObservableProperty]
    public partial bool CanTransfer { get; set; }

    /// <summary>This branch has another service to move goods to (docs/SPRINT-39.md).</summary>
    [ObservableProperty]
    public partial bool CanMove { get; set; }

    public async Task LoadAsync()
    {
        var current = session.Current;
        CanReceive = current?.Has(Permissions.InventoryReceive) == true;
        CanAdjust = current?.Has(Permissions.InventoryAdjust) == true;
        CanCount = current?.Has(Permissions.InventoryCount) == true;
        CanMove = Area is not null && AppChrome.Current?.Businesses.Count > 1 && current?.Has(Permissions.InventoryTransfer) == true;
        OfferExpiring();
        if (!_ready)
        {
            CanTransfer = await RunAsync(async (sp, _) => (await sp.GetRequiredService<StockTransferQueries>().OtherStoresAsync()).Count > 0);
            _ready = true;
        }

        await Categories.LoadAsync(Runner, Area, stockOnly: true);
        await SearchAsync();
    }

    partial void OnSelectedFilterChanged(Option? value)
    {
        foreach (var status in Statuses)
        {
            status.IsSelected = status.Id == (value ?? FilterOptions[0]).Id;
        }

        if (_ready && !_clearing)
        {
            _ = SearchAsync();
        }
    }

    [RelayCommand]
    private void ToggleFilter() => FilterOpen = !FilterOpen;

    [RelayCommand]
    private void PickStatus(ChipRow status) => SelectedFilter = Filters.First(o => o.Id == status.Id);

    [RelayCommand]
    private Task ClearFilterAsync()
    {
        _clearing = true;
        SelectedFilter = FilterOptions[0];
        _clearing = false;
        Categories.Clear();
        return SearchAsync();
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        SelectedItem = null;
        IsExpiringList = SelectedFilter == ExpiringOption;
        if (IsExpiringList)
        {
            await ListExpiringAsync();
            return;
        }

        var text = SearchText.Trim();
        var categories = Categories.SelectedIds;
        var area = Area;
        var filter = (StockFilter)Math.Max(0, Array.IndexOf(FilterOptions, SelectedFilter ?? FilterOptions[0]));
        var result = await RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().ListStockAsync(text, categories, filter, area: area, lowFirst: true));
        if (result is null)
        {
            return;
        }

        var rows = new List<StockListRow>();
        foreach (var r in result.Rows)
        {
            var flag = r.Status switch
            {
                StockStatus.Out => "OUT",
                StockStatus.Low => "LOW",
                _ => string.Empty,
            };
            rows.Add(new StockListRow(r.ProductId, r.Name, r.Sku + (r.Value is { } v ? $" · {Numbers.Money(v)}" : string.Empty), r.OnHandText, flag, CanReceive,
                r.OtherServices is { } others ? $"In other services: {others}" : string.Empty));
        }

        Show(rows);
        FilterText = Filtered(filter == StockFilter.All ? null : Statuses.First(s => s.IsSelected).Title, [.. Categories.Choices.Where(c => c.IsSelected).Select(c => c.Title)]);
        ShowText = result.Truncated ? "Show items" : result.Rows.Count == 1 ? "Show 1 item" : $"Show {result.Rows.Count} items";
        var parts = new List<string> { $"{result.Rows.Count}{(result.Truncated ? "+" : string.Empty)} {(result.Rows.Count == 1 ? "item" : "items")}" };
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

    private static string Filtered(string? status, IReadOnlyList<string> categories)
    {
        List<string> on = status is null ? [] : [status];
        on.AddRange(categories.Count > 3 ? [$"{categories.Count} categories"] : categories);
        return on.Count == 0 ? string.Empty : "Showing: " + string.Join(", ", on);
    }

    public static string Fresh(StockFreshness fresh) => !fresh.IsLinked ? string.Empty
        : fresh.UpdatedAt is not { } at ? "Stock of this branch's other counters has not been downloaded yet."
        : at.ToLocalTime() is var local && local.Date == DateTime.Today ? $"Stock updated {local:t}" : $"Stock updated {local:g}";

    /// <summary>Another counter sold or received something while this list is open.</summary>
    public Task RefreshAsync() => _ready && IsNotBusy ? SearchAsync() : Task.CompletedTask;

    /// <summary>The same items in the same order only get their new numbers, so the list stays where it was scrolled to.</summary>
    private void Show(List<StockListRow> rows)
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
            await navigator.GoToAsync(Routes.ProductEdit, AreaQuery.With(Area, (Routes.IdParameter, row.Id)));
        }
    }

    /// <summary>"Add" beside an item: its page with the Add stock box open.</summary>
    [RelayCommand]
    private Task AddAsync(StockListRow row) => navigator.GoToAsync(Routes.ProductEdit,
        AreaQuery.With(Area, (Routes.IdParameter, row.Id), (Routes.ModeParameter, Routes.AddStockMode)));

    [RelayCommand]
    private Task HistoryAsync() => navigator.GoToAsync(Routes.StockDocuments, AreaQuery.With(Area));

    [RelayCommand]
    private Task CountAsync() => navigator.GoToAsync(Routes.StockDocuments, AreaQuery.With(Area, (Routes.ModeParameter, Routes.CountMode)));

    [RelayCommand]
    private Task ReceiveAsync() => navigator.GoToAsync(Routes.StockDocument,
        AreaQuery.With(Area, (Routes.TypeParameter, StockDocumentType.Delivery)));

    [RelayCommand]
    private Task CorrectAsync() => navigator.GoToAsync(Routes.StockDocument,
        AreaQuery.With(Area, (Routes.TypeParameter, StockDocumentType.Adjustment)));

    [RelayCommand]
    private Task OpenSackAsync() => navigator.GoToAsync(Routes.OpenSack, AreaQuery.With(Area));

    [RelayCommand]
    private Task SerialsAsync() => navigator.GoToAsync(Routes.Serials);

    [RelayCommand]
    private Task MoveAsync() => navigator.GoToAsync(Routes.ServiceMove, AreaQuery.With(Area));

    [RelayCommand]
    private Task TransfersAsync() => navigator.GoToAsync(Routes.Transfers, AreaQuery.With(Area));
}
