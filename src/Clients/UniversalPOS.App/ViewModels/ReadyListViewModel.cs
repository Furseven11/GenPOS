using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>One order card on the ready list.</summary>
public sealed record ReadyCard(ReadyOrderRow Row)
{
    public string Detail
    {
        get
        {
            var type = Row.OrderType switch { OrderType.TakeOut => "Take-out", OrderType.Delivery => "Delivery", _ => "Dine-in" };
            return Row.Name is null ? type : $"{type} · {Row.Name}";
        }
    }

    public string ItemsText => string.Join('\n', Row.Items);

    public string TimeText => Row.IsLate ? $"LATE · {Row.Minutes} min" : $"{Row.Minutes} min";

    public bool IsLate => Row.IsLate;

    public string ActionText => Row.Status switch { KitchenStatus.Preparing => "Mark ready", KitchenStatus.Ready => "Claimed", _ => "Undo" };

    public bool IsPreparing => Row.Status == KitchenStatus.Preparing;

    public bool IsReady => Row.Status == KitchenStatus.Ready;

    public bool IsClaimed => Row.Status == KitchenStatus.Claimed;
}

/// <summary>Preparing, Ready, Claimed (docs/SPRINT-12.md §4). The page refreshes it by itself so the minutes stay right.</summary>
public sealed partial class ReadyListViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session, IKitchenPrinter printer,
    IPrinterSettingsStore printerSettings, ILogger<ReadyListViewModel> logger) : PageViewModel(runner)
{
    public ObservableCollection<ReadyCard> Preparing { get; } = [];

    public ObservableCollection<ReadyCard> Ready { get; } = [];

    public ObservableCollection<ReadyCard> Claimed { get; } = [];

    [ObservableProperty]
    public partial string PreparingTitle { get; set; } = "Preparing";

    [ObservableProperty]
    public partial string ReadyTitle { get; set; } = "Ready";

    [ObservableProperty]
    public partial string ClaimedTitle { get; set; } = "Claimed";

    /// <summary>The column a handheld shows: 0 preparing, 1 ready, 2 claimed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OnPreparing), nameof(OnReady), nameof(OnClaimed))]
    public partial int Column { get; set; }

    public bool OnPreparing => Column == 0;

    public bool OnReady => Column == 1;

    public bool OnClaimed => Column == 2;

    public async Task LoadAsync()
    {
        // The timer keeps asking: never while the screen is locked (it would bring up the lock screen again).
        if (IsBusy || session.Current is null || session.IsLocked)
        {
            return;
        }

        var (list, error) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>().ReadyListAsync());
        if (list is null)
        {
            ErrorMessage = error;
            return;
        }

        Fill(Preparing, list.Preparing);
        Fill(Ready, list.Ready);
        Fill(Claimed, list.Claimed);
        PreparingTitle = $"Preparing · {list.Preparing.Count}";
        ReadyTitle = $"Ready · {list.Ready.Count}";
        ClaimedTitle = $"Claimed · {list.Claimed.Count}";
    }

    /// <summary>Replaces only what changed, so a finger on its way to a button never hits a moved card without reason.</summary>
    private static void Fill(ObservableCollection<ReadyCard> cards, IReadOnlyList<ReadyOrderRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var card = new ReadyCard(rows[i]);
            if (i >= cards.Count)
            {
                cards.Add(card);
            }
            else if (cards[i].Row.Id != rows[i].Id || cards[i].TimeText != card.TimeText || cards[i].Row.Status != rows[i].Status)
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
    private void ShowColumn(string? column) => Column = int.TryParse(column, out var c) ? c : 0;

    /// <summary>The card's one big button: ready, then claimed; on a claimed order it takes the last tap back.</summary>
    [RelayCommand]
    private async Task MoveAsync(ReadyCard? card)
    {
        if (card is null)
        {
            return;
        }

        await StepAsync(card, card.Row.Status switch
        {
            KitchenStatus.Preparing => (h, id) => h.MarkReadyAsync(id),
            KitchenStatus.Ready => (h, id) => h.MarkClaimedAsync(id),
            _ => (h, id) => h.UndoReadyAsync(id),
        });
    }

    [RelayCommand]
    private Task UndoAsync(ReadyCard? card) => card is null ? Task.CompletedTask : StepAsync(card, (h, id) => h.UndoReadyAsync(id));

    private async Task StepAsync(ReadyCard card, Func<OpenOrderHandler, Guid, Task> step)
    {
        await RunAsync((sp, _) => step(sp.GetRequiredService<OpenOrderHandler>(), card.Row.Id));
        var error = ErrorMessage;
        await LoadAsync();
        ErrorMessage = error;
    }

    /// <summary>Prints the order's kitchen ticket again, marked "printed again".</summary>
    [RelayCommand]
    private async Task PrintTicketAsync(ReadyCard? card)
    {
        if (card is null)
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        var tickets = await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>().TicketsAgainAsync(card.Row.Id, width));
        foreach (var t in tickets ?? [])
        {
            try
            {
                if (await printer.PrintAsync(t))
                {
                    Notify.Show(NoticeKind.Success, $"Ticket printed: {t.StationName}.", $"Order {card.Row.Code}");
                }
                else
                {
                    await navigator.ConfirmAsync($"Order {card.Row.Code} · {t.StationName}", string.Join('\n', ReceiptBuilder.ToText(t.Document)), "OK", "Close");
                }
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Kitchen ticket printing failed for {Station}", t.StationName);
                ErrorMessage = $"The printer for {t.StationName} did not respond. Check it and try again.";
            }
        }
    }

    [RelayCommand]
    private Task BackToOrdersAsync() => navigator.BackAsync();
}
