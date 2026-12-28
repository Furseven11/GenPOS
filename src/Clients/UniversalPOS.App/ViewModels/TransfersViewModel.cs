using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.App.ViewModels;

/// <summary>One transfer in the list; <paramref name="Action"/> says what this store still has to do.</summary>
public sealed record TransferListRow(Guid Id, string Title, string Detail, string Action)
{
    public bool HasAction => Action.Length > 0;
}

/// <summary>Stock transfers this store sends and receives (docs/SPRINT-13.md).</summary>
public sealed partial class TransfersViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    /// <summary>The service this screen was opened for; its items come first on a new transfer.</summary>
    public UniversalPOS.Domain.Catalog.BusinessArea? Area { get; set; }

    public ObservableCollection<TransferListRow> Transfers { get; } = [];

    [ObservableProperty]
    public partial TransferListRow? SelectedTransfer { get; set; }

    [ObservableProperty]
    public partial bool ShowFinished { get; set; }

    [ObservableProperty]
    public partial bool HasOtherStores { get; set; } = true;

    public bool OnlyOneStore => !HasOtherStores;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    public partial string Summary { get; set; } = string.Empty;

    public bool HasSummary => Summary.Length > 0;

    partial void OnShowFinishedChanged(bool value) => _ = LoadAsync();

    partial void OnHasOtherStoresChanged(bool value) => OnPropertyChanged(nameof(OnlyOneStore));

    public async Task LoadAsync()
    {
        var openOnly = !ShowFinished;
        var loaded = await RunAsync(async (sp, _) =>
        {
            var queries = sp.GetRequiredService<StockTransferQueries>();
            return new Loaded(await queries.ListAsync(openOnly), (await queries.OtherStoresAsync()).Count > 0);
        });
        if (loaded is null)
        {
            return;
        }

        HasOtherStores = loaded.OtherStores || loaded.List.Rows.Count > 0;
        Transfers.Clear();
        foreach (var r in loaded.List.Rows)
        {
            var title = (r.Incoming ? "From " : "To ") + r.OtherStore + " · " + StockTransferQueries.StatusText(r.Status);
            var detail = string.Join(" · ", new[]
            {
                r.Number, r.Items == 1 ? "1 item" : $"{r.Items} items", r.Date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
            }.Where(x => !string.IsNullOrEmpty(x)));
            Transfers.Add(new TransferListRow(r.Id, title, detail, ActionText(r)));
        }

        Summary = string.Join(" · ", new[]
        {
            loaded.List.ValueOnTheWay is { } v and > 0 ? $"On the way from this branch: {Numbers.Money(v)}" : string.Empty,
            loaded.List.LostThisYear is { } lost and > 0 ? $"Lost in transit this year: {Numbers.Money(lost)}" : string.Empty,
        }.Where(x => x.Length > 0));
    }

    private static string ActionText(StockTransferRow r) => r.Problem switch
    {
        StockTransferProblem.ReceivedTwice => "Received twice: take one receipt back",
        StockTransferProblem.ReceivedAfterCancel => "Cancelled but received: take the receipt back",
        _ when !r.NeedsAction => string.Empty,
        _ => r.Status switch
        {
            StockTransferStatus.Draft => "Not sent yet",
            StockTransferStatus.Difference => "Goods are missing: settle it",
            StockTransferStatus.PartlyReceived => "The rest is coming",
            _ => "Count it when it arrives",
        },
    };

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedTransfer is not { } row)
        {
            return;
        }

        SelectedTransfer = null;
        await navigator.GoToAsync(Routes.Transfer, AreaQuery.With(Area, (Routes.IdParameter, row.Id)));
    }

    [RelayCommand]
    private Task NewAsync() => navigator.GoToAsync(Routes.Transfer, AreaQuery.With(Area));

    private sealed record Loaded(StockTransferList List, bool OtherStores);
}
