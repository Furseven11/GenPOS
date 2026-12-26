using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>One customer's own order on the "Waiting to pay" list.</summary>
public sealed record WaitingOrderRow(SelfOrderRow Row)
{
    public string Title => Row.Name is null ? Row.Code : $"{Row.Code} · {Row.Name}";

    public string Detail => $"{(Row.OrderType == OrderType.TakeOut ? "Take-out" : "Dine-in")} · {Row.ItemCount} item{(Row.ItemCount == 1 ? string.Empty : "s")}"
        + $" · {(Row.Minutes == 0 ? "just now" : $"{Row.Minutes} min ago")} · {Row.SourceName}";

    public string TotalText => Numbers.Money(Row.Total);
}

/// <summary>The "Waiting to pay" list of the fast order screen (docs/SPRINT-19.md §4). It follows new kiosk orders by itself.</summary>
public sealed partial class TillViewModel
{
    /// <summary>Keeps the minutes right, takes expired orders off, and catches up after the screen was locked.</summary>
    private static readonly TimeSpan WaitingRefresh = TimeSpan.FromSeconds(20);

    private readonly SelfOrderSignal _selfOrderSignal;
    private Timer? _waitingTimer;
    private HashSet<Guid>? _seenOrders;

    /// <summary>The customer's own order in the cart; paying takes it off the list.</summary>
    private Guid? _selfOrderId;

    public ObservableCollection<WaitingOrderRow> WaitingOrders { get; } = [];

    public bool ShowWaiting => Panel == TillPanel.Waiting;

    /// <summary>The button shows while self-ordering is on, and as long as an order is left after it was switched off.</summary>
    [ObservableProperty]
    public partial bool CanShowWaiting { get; set; }

    [ObservableProperty]
    public partial bool HasWaiting { get; set; }

    [ObservableProperty]
    public partial string WaitingText { get; set; } = "Waiting to pay";

    private void StartWaiting()
    {
        StopWaiting();
        _selfOrderSignal.OrdersChanged += OnOrdersChanged;
        _waitingTimer = new Timer(_ => _dispatcher.Post(() => _ = RefreshWaitingAsync()), null, WaitingRefresh, WaitingRefresh);
    }

    private void StopWaiting()
    {
        _selfOrderSignal.OrdersChanged -= OnOrdersChanged;
        _waitingTimer?.Dispose();
        _waitingTimer = null;
    }

    private void OnOrdersChanged(object? sender, EventArgs e) => _dispatcher.Post(() => _ = RefreshWaitingAsync());

    private async Task RefreshWaitingAsync()
    {
        var (loaded, error) = await Runner.RunAsync(async (sp, _) =>
        {
            var session = sp.GetRequiredService<ICurrentSession>();
            if (session.Current is null || session.IsLocked)
            {
                return default; // the next refresh after unlocking shows them
            }

            var desk = sp.GetRequiredService<SelfOrderDesk>();
            return (Rows: await desk.WaitingAsync(), On: (await desk.GetSettingsAsync()).Enabled);
        });
        if (error is not null || loaded.Rows is not { } rows)
        {
            return; // a refresh nobody asked for must not put a message over the cashier's work
        }

        var isNew = _seenOrders is { } seen && rows.Any(r => !seen.Contains(r.Id));
        _seenOrders = [.. rows.Select(r => r.Id)];
        var fresh = rows.Select(r => new WaitingOrderRow(r)).ToList();
        if (!fresh.SequenceEqual(WaitingOrders))
        {
            WaitingOrders.Clear();
            foreach (var r in fresh)
            {
                WaitingOrders.Add(r);
            }
        }

        HasWaiting = rows.Count > 0;
        CanShowWaiting = loaded.On || HasWaiting;
        WaitingText = HasWaiting ? $"Waiting to pay · {rows.Count}" : "Waiting to pay";
        if (isNew)
        {
            Notify.Show(NoticeKind.Info, "Tap Waiting to pay to open it.", rows.Count == 1 ? $"Kiosk order {rows[0].Code}" : $"{rows.Count} kiosk orders to pay");
        }
    }

    [RelayCommand]
    private async Task ShowWaitingListAsync()
    {
        if (!CanUseBoard)
        {
            return; // an order is being paid
        }

        ClosePicker();
        ErrorMessage = null;
        await RefreshWaitingAsync();
        Panel = TillPanel.Waiting;
    }

    [RelayCommand]
    private async Task OpenWaitingAsync(WaitingOrderRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (_lines.Count > 0)
        {
            ErrorMessage = _selfOrderId == row.Row.Id ? "This order is already open." : "Hold, pay or clear the current order first.";
            return;
        }

        if (await RunAsync((sp, _) => sp.GetRequiredService<SelfOrderDesk>().OpenAsync(row.Row.Id)) is not { } cart)
        {
            await RefreshWaitingAsync();
            return;
        }

        _selfOrderId = cart.SelfOrderId;
        await PutInCartAsync(cart);
        if (_lines.Count == 0)
        {
            var problem = ErrorMessage; // for example an item that sold out since: it can't be put in the cart
            ResetCart();
            ErrorMessage = problem is null ? null : $"Order {row.Row.Code} can't be opened: {problem}";
        }
    }

    [RelayCommand]
    private async Task RemoveWaitingAsync(WaitingOrderRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (_selfOrderId == row.Row.Id)
        {
            ErrorMessage = "This order is open. Pay it, or clear it first.";
            return;
        }

        if (await _navigator.ConfirmAsync($"Remove order {row.Row.Code}", "Take this unpaid order off the list?", "Remove", "Cancel"))
        {
            await RunAsync((sp, _) => sp.GetRequiredService<SelfOrderDesk>().RemoveAsync(row.Row.Id));
            await RefreshWaitingAsync();
        }
    }
}
