using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Domain.StoreOrders;
using UniversalPOS.Infrastructure.StoreOrders;

namespace UniversalPOS.App.ViewModels;

/// <summary>One QR order on the list.</summary>
public sealed record StoreOrderCard(StoreOrderRow Row, bool IsSelected)
{
    public string TotalText => Numbers.Money(Row.Total);

    public string ItemsText => $"{Row.ItemCount} item{(Row.ItemCount == 1 ? string.Empty : "s")}";

    /// <summary>A new order without a number can't be called about; said instead of when it was sent.</summary>
    public string Note => IsWarning ? "No mobile number" : Row.Note;

    public bool IsWarning => Row is { Status: StoreOrderStatus.New, HasMobile: false };

    public bool IsGood => Row.Status is StoreOrderStatus.Held or StoreOrderStatus.Paid;
}

/// <summary>QR orders of the branch, on the counter that gets them (docs/SPRINT-48.md).</summary>
public sealed partial class StoreOrdersViewModel(
    CommandRunner runner,
    INavigator navigator,
    ICurrentSession session,
    IUiDispatcher dispatcher,
    StoreOrderSignal signal,
    StoreOrderConnection connection,
    StoreOrderViewModel order) : PageViewModel(runner)
{
    /// <summary>Keeps "Sent 3 minutes ago" right.</summary>
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(30);

    private Timer? _timer;
    private Guid? _openId;

    /// <summary>The open order beside the list on a wide screen.</summary>
    public StoreOrderViewModel Order { get; } = order;

    public ObservableCollection<StoreOrderCard> New { get; } = [];

    public ObservableCollection<StoreOrderCard> Held { get; } = [];

    public ObservableCollection<StoreOrderCard> Finished { get; } = [];

    /// <summary>Set by the page: the order opens beside the list, not on a screen of its own.</summary>
    public bool IsWide { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpen))]
    public partial bool ShowFinished { get; set; }

    public bool ShowOpen => !ShowFinished;

    [ObservableProperty]
    public partial string NewTitle { get; set; } = "New, please answer";

    [ObservableProperty]
    public partial string HeldTitle { get; set; } = "Held for pick-up";

    /// <summary>Shown while there is nothing on the open tab.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial string? EmptyText { get; set; }

    public bool IsEmpty => EmptyText is not null;

    [ObservableProperty]
    public partial bool HasNew { get; set; }

    [ObservableProperty]
    public partial bool HasHeld { get; set; }

    /// <summary>Why customers can't order now: paused, or no connection.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; set; }

    public bool HasNotice => Notice is not null;

    [ObservableProperty]
    public partial bool CanPause { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseText))]
    public partial bool IsPaused { get; set; }

    public string PauseText => IsPaused ? "Take orders again" : "Pause new orders";

    public void Start()
    {
        Stop();
        signal.OrdersChanged += OnChanged;
        signal.SettingsChanged += OnChanged;
        connection.StateChanged += OnChanged;
        _timer = new Timer(_ => OnChanged(null, EventArgs.Empty), null, RefreshEvery, RefreshEvery);
    }

    public void Stop()
    {
        signal.OrdersChanged -= OnChanged;
        signal.SettingsChanged -= OnChanged;
        connection.StateChanged -= OnChanged;
        _timer?.Dispose();
        _timer = null;
    }

    private void OnChanged(object? sender, EventArgs e) => dispatcher.Post(() => _ = LoadAsync());

    public async Task LoadAsync()
    {
        if (session.Current is null || session.IsLocked)
        {
            return; // never while the screen is locked: it would bring up the lock screen again
        }

        var ((state, finished), error) = await Runner.ReadAsync(async sp =>
        {
            var desk = sp.GetRequiredService<StoreOrderDesk>();
            return (State: await desk.OpenOrdersAsync(), Finished: await desk.FinishedTodayAsync());
        });
        if (error is not null || state is null)
        {
            ErrorMessage = error;
            return;
        }

        var all = state.New.Concat(state.Held).ToList();
        if (IsWide && (_openId is null || !all.Concat(finished).Any(o => o.Id == _openId)))
        {
            _openId = (ShowFinished ? finished : all).Select(o => (Guid?)o.Id).FirstOrDefault();
        }

        Fill(New, state.New);
        Fill(Held, state.Held);
        Fill(Finished, finished);
        (HasNew, HasHeld) = (New.Count > 0, Held.Count > 0);
        (NewTitle, HeldTitle) = ($"New, please answer · {New.Count}", $"Held for pick-up · {Held.Count}");
        CanPause = state.IsCounter;
        IsPaused = state.PausedUntil is not null;
        Notice = !state.IsCounter ? "This counter gets no new QR orders. The owner chooses the counter on the owner portal."
            : state.PausedUntil is { } until ? $"Paused until {until}. Customers see \"not taking orders now\"."
            : connection.Problem is { } problem ? $"Customers can't order now: {problem}" : null;
        Empty();
        if (IsWide)
        {
            await Order.LoadAsync(_openId);
        }
    }

    private void Empty() => EmptyText = ShowFinished ? Finished.Count == 0 ? "No finished orders today." : null
        : New.Count + Held.Count == 0 ? "No QR orders now. New ones show here and on Sell." : null;

    /// <summary>Replaces only what changed, so a finger on its way to an order never hits another one.</summary>
    private void Fill(ObservableCollection<StoreOrderCard> cards, IReadOnlyList<StoreOrderRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var card = new StoreOrderCard(rows[i], IsWide && rows[i].Id == _openId);
            if (i >= cards.Count)
            {
                cards.Add(card);
            }
            else if (cards[i] != card)
            {
                cards[i] = card;
            }
        }

        while (cards.Count > rows.Count)
        {
            cards.RemoveAt(cards.Count - 1);
        }
    }

    [RelayCommand]
    private async Task ShowTabAsync(string? tab)
    {
        ShowFinished = tab == "finished";
        Empty();
        if (IsWide)
        {
            _openId = (ShowFinished ? Finished : New.Concat(Held)).Select(c => (Guid?)c.Row.Id).FirstOrDefault();
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task OpenAsync(StoreOrderCard? card)
    {
        if (card is null)
        {
            return;
        }

        _openId = card.Row.Id;
        if (IsWide)
        {
            await LoadAsync();
            return;
        }

        await navigator.GoToAsync(Routes.StoreOrder, new Dictionary<string, object> { [Routes.IdParameter] = card.Row.Id });
    }

    [RelayCommand]
    private async Task PauseAsync()
    {
        var pause = !IsPaused;
        if (pause && !await navigator.ConfirmAsync("Pause new orders?", "Customers can't send orders for 30 minutes. Orders on the list stay. You can start again at any time.", "Pause", "Cancel"))
        {
            return;
        }

        await RunAsync((sp, _) => sp.GetRequiredService<StoreOrderDesk>().SetPausedAsync(pause));
    }
}
