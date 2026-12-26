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

    /// <summary>What happens to unpaid orders, with the store's own time limit.</summary>
    [ObservableProperty]
    public partial string WaitingNote { get; set; } = string.Empty;

    /// <summary>Set while the cashier paused the kiosks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KiosksPaused))]
    [NotifyPropertyChangedFor(nameof(PauseButtonText))]
    public partial string? PausedText { get; set; }

    public bool KiosksPaused => PausedText is not null;

    public string PauseButtonText => KiosksPaused ? "Take self-orders again" : "Pause self-ordering";

    private void StartWaiting()
    {
        StopWaiting();
        _selfOrderSignal.OrdersChanged += OnOrdersChanged;
        _selfOrderSignal.Attacked += OnAttacked;
        _waitingTimer = new Timer(_ => _dispatcher.Post(() => _ = RefreshWaitingAsync()), null, WaitingRefresh, WaitingRefresh);
    }

    private void StopWaiting()
    {
        _selfOrderSignal.OrdersChanged -= OnOrdersChanged;
        _selfOrderSignal.Attacked -= OnAttacked;
        _waitingTimer?.Dispose();
        _waitingTimer = null;
    }

    private void OnOrdersChanged(object? sender, EventArgs e) => _dispatcher.Post(() => _ = RefreshWaitingAsync());

    private void OnAttacked(object? sender, EventArgs e) => _dispatcher.Post(() =>
        Notify.Show(NoticeKind.Warning, "It was blocked and nothing was taken from it. Tell the owner.", "A device on the Wi-Fi tried to get into self-ordering"));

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
            return (Rows: await desk.WaitingAsync(), Settings: await desk.GetSettingsAsync());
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
        CanShowWaiting = loaded.Settings.AnyEnabled || HasWaiting;
        WaitingNote = $"Orders customers made on the kiosk or their phone. The kitchen gets an order when it is paid. Unpaid ones go away after {loaded.Settings.UnpaidMinutes} minutes.";
        PausedText = loaded.Settings.AnyEnabled && loaded.Settings.PauseEnd(DateTimeOffset.UtcNow) is { } until
            ? $"Self-ordering is paused until {until.ToLocalTime():h:mm tt}. Customers are told to order at the counter." : null;
        WaitingText = HasWaiting ? $"Waiting to pay · {rows.Count}" : "Waiting to pay";
        if (isNew)
        {
            Notify.Show(NoticeKind.Info, "Tap Waiting to pay to open it.", rows.Count == 1 ? $"New order {rows[0].Code}" : $"{rows.Count} orders to pay");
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
    private async Task PauseKiosksAsync()
    {
        var pause = !KiosksPaused;
        if (pause && !await _navigator.ConfirmAsync("Pause self-ordering", "Kiosks and phones take no orders for 30 minutes and send customers to the counter. You can start them again at any time.", "Pause", "Cancel"))
        {
            return;
        }

        await RunAsync((sp, _) => sp.GetRequiredService<SelfOrderDesk>().SetPausedAsync(pause));
        await RefreshWaitingAsync();
    }

    [RelayCommand]
    private async Task RemoveAllWaitingAsync()
    {
        var open = _selfOrderId is { } id && _lines.Count > 0 ? id : (Guid?)null;
        if (await _navigator.ConfirmAsync("Remove all unpaid orders", "Take every order on this list off it? An order that is open in the cart stays.", "Remove all", "Cancel"))
        {
            await RunAsync((sp, _) => sp.GetRequiredService<SelfOrderDesk>().RemoveAllAsync(open));
            await RefreshWaitingAsync();
        }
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
