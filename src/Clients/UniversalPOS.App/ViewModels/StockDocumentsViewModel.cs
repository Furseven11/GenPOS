using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>Drafts and recent stock documents of this store, and buttons to start new ones.</summary>
public sealed partial class StockDocumentsViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    private readonly Dictionary<Guid, StockDocumentType> _types = [];

    public ObservableCollection<ListRow> Documents { get; } = [];

    /// <summary>The business this screen was opened for; null lists the whole store.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading))]
    public partial BusinessArea? Area { get; set; }

    /// <summary>"Count stock": only the count sheets, and the button that starts one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(ShowOpening), nameof(ShowStart))]
    public partial bool Counting { get; set; }

    public string Heading => AreaQuery.Heading(Area, Counting ? "Count stock" : "Stock history");

    public bool ShowOpening => CanReceive && !Counting;

    public bool ShowStart => CanCount && Counting;

    /// <summary>Counts one category instead of everything.</summary>
    public CategoryFilter Categories => field ??= new(() => Task.CompletedTask);

    [ObservableProperty]
    public partial ListRow? SelectedDocument { get; set; }

    [ObservableProperty]
    public partial bool ShowPosted { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpening))]
    public partial bool CanReceive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStart))]
    public partial bool CanCount { get; set; }

    [ObservableProperty]
    public partial bool CountBlind { get; set; }

    public async Task LoadAsync()
    {
        var current = session.Current;
        CanReceive = current?.Has(Permissions.InventoryReceive) == true;
        CanCount = current?.Has(Permissions.InventoryCount) == true;
        if (Counting)
        {
            await Categories.LoadAsync(Runner, Area, stockOnly: true);
        }

        await RefreshAsync();
    }

    partial void OnShowPostedChanged(bool value) => _ = RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var (showPosted, area) = (ShowPosted, Area);
        var list = await RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().ListDocumentsAsync(showPosted, 200, area: area));
        if (list is null)
        {
            return;
        }

        Documents.Clear();
        _types.Clear();
        foreach (var d in list.Where(d => !Counting || d.Type == StockDocumentType.Count))
        {
            _types[d.Id] = d.Type;
            Documents.Add(new ListRow(d.Id, d.Title, $"{d.Date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)} · {d.Detail}"));
        }
    }

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedDocument is not { } row)
        {
            return;
        }

        SelectedDocument = null;
        var route = _types.GetValueOrDefault(row.Id) == StockDocumentType.Count ? Routes.StockCount : Routes.StockDocument;
        await navigator.GoToAsync(route, AreaQuery.With(Area, (Routes.IdParameter, row.Id)));
    }

    [RelayCommand]
    private Task NewAsync(string type) => navigator.GoToAsync(Routes.StockDocument,
        AreaQuery.With(Area, (Routes.TypeParameter, Enum.Parse<StockDocumentType>(type))));

    [RelayCommand]
    private async Task StartCountAsync()
    {
        // Goods that arrived but were not received yet would be counted now and added again later.
        var incoming = await RunAsync((sp, _) => sp.GetRequiredService<StockTransferQueries>().ToReceiveAsync());
        if (incoming > 0 && !await navigator.ConfirmAsync("Transfers not received yet",
                $"{incoming} transfer(s) from other branches are not received yet. If the goods are already here, receive them first, or they will be counted twice. Start the count anyway?",
                "Start count", "Not yet"))
        {
            return;
        }

        // A count records the difference with the stock shown here, so the other counters' sales must be in it.
        var problems = await RunAsync((sp, _) => sp.GetRequiredService<StockFreshnessHandler>().BeforeCountAsync());
        if (problems is { Count: > 0 } && !await navigator.ConfirmAsync("Not a good moment to count",
                string.Join("\n", problems) + "\n\nA count now can make the stock of all counters wrong. Start anyway?", "Start count", "Not yet"))
        {
            return;
        }

        var (blind, area, category) = (CountBlind, Area, Categories.SelectedId);
        var id = await RunAsync((sp, approvalId) =>
            sp.GetRequiredService<InventoryHandler>().StartCountAsync(new StartCountCommand(category, blind, approvalId, area)));
        if (id != Guid.Empty)
        {
            await navigator.GoToAsync(Routes.StockCount, AreaQuery.With(Area, (Routes.IdParameter, id)));
        }
    }
}
