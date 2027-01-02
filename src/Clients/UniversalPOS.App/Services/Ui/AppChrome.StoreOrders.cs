using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Domain.Catalog;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.Services.Ui;

/// <summary>New QR orders on every screen of the counter that gets them (docs/SPRINT-48.md): the menu row, the bag on Sell and a message elsewhere.</summary>
public sealed partial class AppChrome
{
    /// <summary>This counter gets the branch's QR orders, or still has some.</summary>
    private bool _storeOrdersOn;

    private HashSet<Guid>? _seenStoreOrders;

    public bool StoreOrdersOn => _storeOrdersOn;

    /// <summary>Orders nobody answered yet, on the bag. Null = none.</summary>
    [ObservableProperty]
    public partial string? NewStoreOrders { get; set; }

    /// <summary>The order that waits longest for an answer, for the strip on Sell.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FirstStoreOrderTitle), nameof(FirstStoreOrderDetail))]
    public partial StoreOrderRow? FirstStoreOrder { get; set; }

    public string FirstStoreOrderTitle => FirstStoreOrder is { } o ? $"New order {o.Code} · {ViewModels.Numbers.Money(o.Total)}" : string.Empty;

    public string FirstStoreOrderDetail => FirstStoreOrder is { } o ? $"{o.Name} · {char.ToLowerInvariant(o.PickUp[0])}{o.PickUp[1..]}" : string.Empty;

    private void FollowStoreOrders(StoreOrderSignal signal)
    {
        void Refresh(object? sender, EventArgs e) => MainThread.BeginInvokeOnMainThread(() => _ = RefreshStoreOrdersAsync());
        signal.OrdersChanged += Refresh;
        signal.SettingsChanged += Refresh;
    }

    /// <summary>Re-reads the orders; called by itself when one comes or changes.</summary>
    public async Task RefreshStoreOrdersAsync()
    {
        if (_session.Current is not { } current || _session.IsLocked)
        {
            return; // the next refresh after unlocking shows them
        }

        var (state, _) = current.Has(Permissions.SalesSell)
            ? await _runner.ReadAsync<StoreOrderDeskState?>(async sp =>
            {
                var desk = sp.GetRequiredService<StoreOrderDesk>();
                return await desk.IsCounterAsync() ? await desk.OpenOrdersAsync() : null;
            })
            : default;
        var on = state is not null;
        IReadOnlyList<StoreOrderRow> fresh = state?.New ?? [];
        if (_storeOrdersOn != on)
        {
            _storeOrdersOn = on;
            OnPropertyChanged(nameof(StoreOrdersOn));
            ShowItems(_session.Current);
        }

        (NewStoreOrders, FirstStoreOrder) = (fresh.Count == 0 ? null : fresh.Count > 99 ? "99+" : $"{fresh.Count}", fresh.Count == 0 ? null : fresh[0]);
        if (Items.FirstOrDefault(i => i.Service == ServiceMenu.Store && i.Tool?.Tool == ServiceTool.Orders) is { } row)
        {
            row.Count = NewStoreOrders is { } n ? $"{n} new" : null;
        }

        var unseen = fresh.Where(o => _seenStoreOrders?.Contains(o.Id) == false).ToList();
        _seenStoreOrders = [.. fresh.Select(o => o.Id)];
        var screen = Shell.Current?.CurrentPage is { } page ? Routing.GetRoute(page) : null;
        if (unseen.Count > 0 && screen is not (Routes.Till or Routes.StoreOrders))
        {
            _runner.Notifier.Show(NoticeKind.Info, "Open Store, then QR orders, to answer.", unseen.Count == 1 ? $"New QR order {unseen[0].Code}" : $"{unseen.Count} new QR orders");
        }
    }

    [RelayCommand]
    private Task OpenStoreOrdersAsync() =>
        _navigator.GoToAsync(Routes.StoreOrders, ParametersOf(ServiceMenu.Store, ServiceMenu.Store.Tool(ServiceTool.Orders)!));

    [RelayCommand]
    private Task OpenFirstStoreOrderAsync() =>
        FirstStoreOrder is { } order ? _navigator.GoToAsync(Routes.StoreOrder, new Dictionary<string, object> { [Routes.IdParameter] = order.Id }) : Task.CompletedTask;
}
