using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Inventory;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>Drafts and recent stock documents of this store, and buttons to start new ones.</summary>
public sealed partial class StockDocumentsViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    private readonly Dictionary<Guid, StockDocumentType> _types = [];

    public ObservableCollection<ListRow> Documents { get; } = [];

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

    public Task LoadAsync()
    {
        var current = session.Current;
        CanReceive = current?.Has(Permissions.InventoryReceive) == true;
        CanAdjust = current?.Has(Permissions.InventoryAdjust) == true;
        CanCount = current?.Has(Permissions.InventoryCount) == true;
        return RefreshAsync();
    }

    partial void OnShowPostedChanged(bool value) => _ = RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        var showPosted = ShowPosted;
        var list = await RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().ListDocumentsAsync(showPosted, 200));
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
        await navigator.GoToAsync(route, new Dictionary<string, object> { [Routes.IdParameter] = row.Id });
    }

    [RelayCommand]
    private Task NewAsync(string type) => navigator.GoToAsync(Routes.StockDocument,
        new Dictionary<string, object> { [Routes.TypeParameter] = Enum.Parse<StockDocumentType>(type) });

    [RelayCommand]
    private Task OpenSackAsync() => navigator.GoToAsync(Routes.OpenSack);

    [RelayCommand]
    private async Task StartCountAsync()
    {
        var blind = CountBlind;
        var id = await RunAsync((sp, approvalId) =>
            sp.GetRequiredService<InventoryHandler>().StartCountAsync(new StartCountCommand(null, blind, approvalId)));
        if (id != Guid.Empty)
        {
            await navigator.GoToAsync(Routes.StockCount, new Dictionary<string, object> { [Routes.IdParameter] = id });
        }
    }
}
