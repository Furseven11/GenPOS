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

    public string Heading => AreaQuery.Heading(Area, "Receive, count and history");

    [ObservableProperty]
    public partial ListRow? SelectedDocument { get; set; }

    [ObservableProperty]
    public partial bool ShowPosted { get; set; } = true;

    [ObservableProperty]
    public partial bool CanReceive { get; set; }

    [ObservableProperty]
    public partial bool CanAdjust { get; set; }

    [ObservableProperty]
    public partial bool CanCount { get; set; }

    [ObservableProperty]
    public partial bool CountBlind { get; set; }

    [ObservableProperty]
    public partial bool CanTransfer { get; set; }

    public async Task LoadAsync()
    {
        var current = session.Current;
        CanReceive = current?.Has(Permissions.InventoryReceive) == true;
        CanAdjust = current?.Has(Permissions.InventoryAdjust) == true;
        CanCount = current?.Has(Permissions.InventoryCount) == true;
        CanTransfer = await RunAsync(async (sp, _) => (await sp.GetRequiredService<StockTransferQueries>().OtherStoresAsync()).Count > 0);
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
        foreach (var d in list)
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
    private Task OpenSackAsync() => navigator.GoToAsync(Routes.OpenSack);

    [RelayCommand]
    private Task TransfersAsync() => navigator.GoToAsync(Routes.Transfers);

    [RelayCommand]
    private async Task StartCountAsync()
    {
        // Goods that arrived but were not received yet would be counted now and added again later.
        var incoming = await RunAsync((sp, _) => sp.GetRequiredService<StockTransferQueries>().ToReceiveAsync());
        if (incoming > 0 && !await navigator.ConfirmAsync("Transfers not received yet",
                $"{incoming} transfer(s) from other stores are not received yet. If the goods are already here, receive them first, or they will be counted twice. Start the count anyway?",
                "Start count", "Not yet"))
        {
            return;
        }

        // A count records the difference with the stock shown here, so the other tills' sales must be in it.
        var problems = await RunAsync((sp, _) => sp.GetRequiredService<StockFreshnessHandler>().BeforeCountAsync());
        if (problems is { Count: > 0 } && !await navigator.ConfirmAsync("Not a good moment to count",
                string.Join("\n", problems) + "\n\nA count now can make the stock of all tills wrong. Start anyway?", "Start count", "Not yet"))
        {
            return;
        }

        var (blind, area) = (CountBlind, Area);
        var id = await RunAsync((sp, approvalId) =>
            sp.GetRequiredService<InventoryHandler>().StartCountAsync(new StartCountCommand(null, blind, approvalId, area)));
        if (id != Guid.Empty)
        {
            await navigator.GoToAsync(Routes.StockCount, new Dictionary<string, object> { [Routes.IdParameter] = id });
        }
    }
}
