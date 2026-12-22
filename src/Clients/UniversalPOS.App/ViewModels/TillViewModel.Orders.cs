using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>An open order in the Orders panel.</summary>
public sealed record OpenOrderListRow(OpenOrderRow Row, DateTimeOffset Now)
{
    public string Title => Row.Label;

    public string Detail
    {
        get
        {
            var minutes = Math.Max(0, (int)(Now - Row.OpenedAt).TotalMinutes);
            var parts = new List<string>
            {
                Row.OrderType == OrderType.TakeOut ? "Take-out" : "Dine-in",
                minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60} min",
                $"{Row.ItemCount} item{(Row.ItemCount == 1 ? string.Empty : "s")}",
            };
            if (Row.GuestCount > 0)
            {
                parts.Insert(1, $"{Row.GuestCount} guest{(Row.GuestCount == 1 ? string.Empty : "s")}");
            }

            if (Row.UnsentCount > 0)
            {
                parts.Add($"{Row.UnsentCount} not sent");
            }

            if (Row.BillPrinted)
            {
                parts.Add("bill printed");
            }

            if (Row.Paid > 0)
            {
                parts.Add($"{Numbers.Money(Row.Paid)} paid");
            }

            return string.Join(" · ", parts) + $" · {Row.OpenedByName}";
        }
    }

    public string TotalText => Row.Total is { } t ? Numbers.Money(t) : "-";
}

/// <summary>
/// Open orders on the till (Sprint 08e Step 2): save the cart as an order by number and name ("#3 Juan"), open it again
/// later to add items, send new items to the kitchen, cancel a sent item with a manager, move an item or merge orders,
/// and pay it like any sale. No tables (the owner's carinderia has none).
/// </summary>
public sealed partial class TillViewModel
{
    private OpenOrderView? _order;
    private bool _orderDirty;

    public ObservableCollection<OpenOrderListRow> OpenOrders { get; } = [];

    [ObservableProperty]
    public partial bool NoOpenOrders { get; set; }

    public bool ShowOrders => Panel == TillPanel.Orders;

    public bool ShowTicket => Panel == TillPanel.Ticket;

    /// <summary>The cart is an open order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoOrder), nameof(CanHold))]
    public partial bool HasOrder { get; set; }

    public bool NoOrder => !HasOrder;

    /// <summary>Hold is for ordinary carts; an open order is saved instead.</summary>
    public bool CanHold => !HasOrder;

    [ObservableProperty]
    public partial string OrderTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OrderDetail { get; set; } = string.Empty;

    /// <summary>"Send to kitchen" is shown (kitchen tickets on).</summary>
    [ObservableProperty]
    public partial bool KitchenTicketsOn { get; set; }

    /// <summary>The selected cart line was sent to the kitchen: it can be cancelled (manager), not changed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedNotSent))]
    public partial bool SelectedIsSent { get; set; }

    public bool SelectedNotSent => !SelectedIsSent;

    /// <summary>The selected line can be moved to another order (an item, not an add-on, on an open order).</summary>
    [ObservableProperty]
    public partial bool CanMoveSelected { get; set; }

    [ObservableProperty]
    public partial string TicketText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TicketTitle { get; set; } = "Kitchen ticket";

    [ObservableProperty]
    public partial string TicketNote { get; set; } = "No kitchen printer is set up on this device, so the ticket is shown here.";

    private void ResetOrderLink()
    {
        _order = null;
        _orderDirty = false;
        HasOrder = false;
        OrderTitle = OrderDetail = string.Empty;
        SelectedIsSent = false;
        CanMoveSelected = false;
    }

    private bool IsSent(int index) => index >= 0 && index < _lines.Count && _lines[index].SentAt is not null;

    private string? KitchenText(int index) =>
        index < _lines.Count && _lines[index].SentAt is { } at
            ? $"Sent to kitchen {at.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)}"
            : _order is not null && KitchenTicketsOn ? "Not sent yet" : null;

    /// <summary>Called after every accepted cart change.</summary>
    private void OnLinesChanged()
    {
        if (_order is not null)
        {
            _orderDirty = true;
            UpdateOrderDetail();
        }
    }

    private void OnSelectionChanged()
    {
        var index = Selected?.Index ?? -1;
        SelectedIsSent = IsSent(index);
        CanMoveSelected = _order is not null && index >= 0 && index < _lines.Count && _lines[index].AddOnOf is null;
    }

    /// <summary>Message when a change would touch a line already sent to the kitchen; null when allowed.</summary>
    private string? SentBlock(int index) =>
        IsSent(index) ? "This item was sent to the kitchen. To change it, use Cancel item (manager) and add it again." : null;

    private void UpdateOrderDetail()
    {
        if (_order is null)
        {
            return;
        }

        var unsent = _lines.Count(l => l.SentAt is null);
        var parts = new List<string>
        {
            CurrentOrderType switch { OrderType.TakeOut => "Take-out", OrderType.Delivery => ChannelText, _ => "Dine-in" },
        };
        if (_order.GuestCount > 0)
        {
            parts.Add($"{_order.GuestCount} guest{(_order.GuestCount == 1 ? string.Empty : "s")}");
        }

        if (KitchenTicketsOn)
        {
            parts.Add(unsent == 0 ? "all sent to kitchen" : $"{unsent} not sent");
        }

        if (_order.BillPrints > 0)
        {
            parts.Add(_order.BillPrints == 1 ? "bill printed" : $"bill printed {_order.BillPrints}×");
        }

        if (_order.Payments is { Count: > 0 } paid)
        {
            parts.Add($"{paid.Count} bill(s) paid {Numbers.Money(paid.Sum(p => p.Total))}");
        }

        if (_orderDirty)
        {
            parts.Add("changes not saved");
        }

        OrderTitle = $"Order {_order.Label}";
        OrderDetail = string.Join(" · ", parts);
    }

    /// <summary>Shows an order in the cart (after opening or saving it).</summary>
    private async Task LoadOrderAsync(OpenOrderView view)
    {
        _order = view;
        KitchenTicketsOn = view.KitchenTickets;
        HasOrder = true;
        CustomerName = view.Cart.CustomerName ?? string.Empty;
        if (view.Cart.CustomerId is { } customerId)
        {
            _customerId = customerId;
            CustomerInfo = $"{CustomerName} · tap Find to see the balance";
        }

        SaleDiscountPercent = view.Cart.SaleDiscountPercent;
        SaleDiscountText = view.Cart.SaleDiscount == 0 ? string.Empty : view.Cart.SaleDiscount.ToString("0.##", CultureInfo.CurrentCulture);
        WholesaleAll = view.Cart.PriceMode == PriceMode.WholesaleAll;
        CurrentOrderType = view.OrderType;
        SetChannel(view.Cart.ChannelId, view.Cart.ChannelOrderId);
        _containerRemoved = true; // the order already has the container line, or it was removed on purpose
        // SC/PWD ticks are not kept on the order: carry them over to the same lines (saving keeps the line order).
        var before = _lines;
        var incoming = view.Cart.Lines.Select((l, i) =>
        {
            var old = before.FirstOrDefault(b => b.OrderLineId is not null && b.OrderLineId == l.OrderLineId)
                      ?? (before.Count == view.Cart.Lines.Count && before[i].ProductId == l.ProductId ? before[i] : null);
            return old?.Picks is { Count: > 0 } picks && picks.Sum(p => p.Quantity) <= l.Quantity ? l with { Picks = picks } : l;
        }).ToList();
        await ChangeAsync(lines =>
        {
            lines.Clear();
            lines.AddRange(incoming);
            return null;
        });
        _orderDirty = false;
        UpdateOrderDetail();
    }

    // ---- Orders panel ----
    [RelayCommand]
    private async Task ShowOrdersAsync()
    {
        var rows = await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>().ListAsync());
        if (rows is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        OpenOrders.Clear();
        foreach (var r in rows)
        {
            OpenOrders.Add(new OpenOrderListRow(r, now));
        }

        NoOpenOrders = OpenOrders.Count == 0;
        Panel = TillPanel.Orders;
    }

    [RelayCommand]
    private async Task OpenOrderAsync(OpenOrderListRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (_order?.Id != row.Row.Id && _lines.Count > 0)
        {
            ErrorMessage = HasOrder ? "Save or put away the current order first." : "Save, hold or clear the current cart first.";
            return;
        }

        var view = await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>().GetAsync(row.Row.Id));
        if (view is null)
        {
            return;
        }

        Panel = TillPanel.Tiles;
        await LoadOrderAsync(view);
    }

    // ---- Save / send / put away ----
    /// <summary>Saves the cart as a new open order (asks for a name and guests) or saves the changes to the open order.</summary>
    [RelayCommand]
    private async Task SaveOrderAsync()
    {
        if (await SaveOrderCoreAsync() is { } view)
        {
            Notify.Show(NoticeKind.Success, KitchenTicketsOn && view.UnsentCount > 0
                ? "Saved. Tap Send to kitchen to print the new items."
                : "Saved. Find it under Orders.", $"Order {view.Label}");
        }
    }

    /// <summary>Saves when needed; returns the order as saved, or null when cancelled or refused.</summary>
    private async Task<OpenOrderView?> SaveOrderCoreAsync()
    {
        if (_lines.Count == 0)
        {
            ErrorMessage = "Add the items first.";
            return null;
        }

        string? name;
        int guests;
        if (_order is null)
        {
            name = await _navigator.PromptAsync("New order", "Customer's name or a marker, e.g. Juan or Table 3 (optional)", "Next", 40);
            if (name is null)
            {
                return null;
            }

            var guestText = await _navigator.PromptAsync("New order", "Number of guests (optional)", "Save", 3);
            if (guestText is null)
            {
                return null;
            }

            guests = 0;
            if (!string.IsNullOrWhiteSpace(guestText) && (!int.TryParse(guestText.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out guests)))
            {
                ErrorMessage = "Guests must be a whole number.";
                return null;
            }
        }
        else if (!_orderDirty)
        {
            return _order;
        }
        else
        {
            name = _order.Name;
            guests = _order.GuestCount;
        }

        var cart = BuildCart(_lines);
        if (cart is null)
        {
            return null;
        }

        var orderType = CurrentOrderType;
        var current = _order;
        var view = await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>()
            .SaveAsync(new SaveOpenOrderCommand(current?.Id, name, orderType, guests, cart with { Special = null }, current?.Version)));
        if (view is null)
        {
            return null;
        }

        if (_special is not null)
        {
            Notify.Show(NoticeKind.Info, "The SC/PWD details are entered again at payment; they are not kept on an open order.");
        }

        await LoadOrderAsync(view);
        return view;
    }

    /// <summary>Saves, then prints the items not yet sent, one ticket per station.</summary>
    [RelayCommand]
    private async Task SendToKitchenAsync()
    {
        var saved = await SaveOrderCoreAsync();
        if (saved is null)
        {
            return;
        }

        var width = _printerSettings.Get().PaperWidth;
        var result = await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>().SendToKitchenAsync(saved.Id, width));
        if (result?.Order is null)
        {
            return;
        }

        await LoadOrderAsync(result.Order);
        await PrintTicketsAsync(result.Tickets, "Sent to the kitchen");
    }

    /// <summary>Prints kitchen tickets; any that has no printer on this device is shown on screen instead.</summary>
    private async Task PrintTicketsAsync(IReadOnlyList<KitchenTicketPrint> tickets, string done)
    {
        if (tickets.Count == 0)
        {
            return;
        }

        var (shown, failed) = await SendTicketsAsync(tickets);
        if (failed.Count > 0)
        {
            ErrorMessage = $"The printer for {string.Join(", ", failed)} did not respond. The ticket is on screen: tell the kitchen, then check the printer.";
        }
        else
        {
            Notify.Show(NoticeKind.Success, tickets.Count == 1 ? $"{done}: {tickets[0].StationName}." : $"{done}: {string.Join(", ", tickets.Select(t => t.StationName))}.");
        }

        if (shown.Count > 0)
        {
            TicketTitle = "Kitchen ticket";
            TicketNote = "No kitchen printer is set up on this device, so the ticket is shown here.";
            TicketText = string.Join("\n\n", shown);
            Panel = TillPanel.Ticket;
        }
    }

    /// <summary>Sends each ticket to its station's printer; returns the texts of those no printer took and the stations that failed.</summary>
    private async Task<(List<string> Shown, List<string> Failed)> SendTicketsAsync(IReadOnlyList<KitchenTicketPrint> tickets)
    {
        var shown = new List<string>();
        var failed = new List<string>();
        foreach (var t in tickets)
        {
            try
            {
                if (!await _kitchenPrinter.PrintAsync(t))
                {
                    shown.Add(string.Join('\n', ReceiptBuilder.ToText(t.Document)));
                }
            }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "Kitchen ticket printing failed for {Station}", t.StationName);
                failed.Add(t.StationName);
                shown.Add(string.Join('\n', ReceiptBuilder.ToText(t.Document)));
            }
        }

        return (shown, failed);
    }

    /// <summary>Saves the order and clears the till for the next customer; the order stays under Orders.</summary>
    [RelayCommand]
    private async Task PutAwayOrderAsync()
    {
        if (_order is null)
        {
            return;
        }

        if (_orderDirty && await SaveOrderCoreAsync() is null)
        {
            return;
        }

        var label = _order?.Label;
        ResetCart();
        Notify.Show(NoticeKind.Info, "Find it under Orders.", $"Order {label} kept");
    }

    /// <summary>More actions on the open order: name and guests, merge another order into it, cancel it.</summary>
    [RelayCommand]
    private async Task OrderMoreAsync()
    {
        if (_order is null)
        {
            return;
        }

        const string bill = "Print bill";
        const string split = "Split bill";
        const string rename = "Change name and guests";
        const string merge = "Merge another order into this one";
        const string cancel = "Cancel this order";
        var choice = await _navigator.ChooseAsync($"Order {_order.Label}", [bill, split, rename, merge, cancel]);
        switch (choice)
        {
            case bill:
                await PrintBillAsync();
                break;
            case split:
                await ShowSplitAsync();
                break;
            case rename:
                await RenameOrderAsync();
                break;
            case merge:
                await MergeIntoThisAsync();
                break;
            case cancel:
                await CancelWholeOrderAsync();
                break;
        }
    }

    private async Task RenameOrderAsync()
    {
        var order = _order!;
        var name = await _navigator.PromptAsync($"Order {order.Label}", $"Name or marker (now: {order.Name ?? "none"}; empty = none)", "Next", 40);
        if (name is null)
        {
            return;
        }

        var guestText = await _navigator.PromptAsync($"Order {order.Label}", $"Number of guests (now: {order.GuestCount})", "Save", 3);
        if (guestText is null)
        {
            return;
        }

        var guests = order.GuestCount;
        if (!string.IsNullOrWhiteSpace(guestText) && !int.TryParse(guestText.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out guests))
        {
            ErrorMessage = "Guests must be a whole number.";
            return;
        }

        var cart = BuildCart(_lines);
        if (cart is null)
        {
            return;
        }

        var orderType = CurrentOrderType;
        var view = await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>()
            .SaveAsync(new SaveOpenOrderCommand(order.Id, name, orderType, guests, cart with { Special = null }, order.Version)));
        if (view is not null)
        {
            await LoadOrderAsync(view);
        }
    }

    private async Task MergeIntoThisAsync()
    {
        if (_orderDirty && await SaveOrderCoreAsync() is null)
        {
            return;
        }

        var into = _order!;
        var others = (await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>().ListAsync()))?.Where(r => r.Id != into.Id).ToList();
        if (others is null)
        {
            return;
        }

        if (others.Count == 0)
        {
            ErrorMessage = "There is no other open order to merge.";
            return;
        }

        var labels = others.Select(o => o.Label).ToList();
        var pick = await _navigator.ChooseAsync($"Merge into {into.Label}", labels);
        if (pick is null)
        {
            return;
        }

        var from = others[labels.IndexOf(pick)];
        var view = await RunAsync((sp, approvalId) => sp.GetRequiredService<OpenOrderHandler>()
            .MergeAsync(new MergeOrdersCommand(from.Id, into.Id, approvalId)));
        if (view is not null)
        {
            await LoadOrderAsync(view);
            Notify.Show(NoticeKind.Success, $"{from.Label} merged into {view.Label}.");
        }
    }

    private async Task CancelWholeOrderAsync()
    {
        var order = _order!;
        var reason = await _navigator.PromptAsync($"Cancel order {order.Label}",
            "Why is the order cancelled? Items already sent to the kitchen need a manager and print a CANCEL ticket.", "Cancel order", 200);
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var width = _printerSettings.Get().PaperWidth;
        var result = await RunAsync((sp, approvalId) => sp.GetRequiredService<OpenOrderHandler>()
            .CancelOrderAsync(new CancelOpenOrderCommand(order.Id, reason, approvalId), width));
        if (result is null)
        {
            return;
        }

        ResetCart();
        Panel = TillPanel.Tiles;
        await PrintTicketsAsync(result.Tickets, "Cancel sent to the kitchen");
        Notify.Show(NoticeKind.Info, $"Order {order.Label} cancelled.");
    }

    // ---- Sent items ----
    /// <summary>Cancels all or some of the selected sent item: reason and manager, prints a CANCEL ticket.</summary>
    [RelayCommand]
    private async Task CancelSentItemAsync()
    {
        if (_order is null || Selected is not { } row || !IsSent(row.Index) || _lines[row.Index].OrderLineId is not { } lineId)
        {
            return;
        }

        if (_orderDirty && await SaveOrderCoreAsync() is null)
        {
            return;
        }

        var qty = row.Line.Quantity;
        if (qty > 1)
        {
            var text = await _navigator.PromptAsync($"Cancel {row.Line.Name}", $"How many to cancel? (1 to {Numbers.Quantity(qty)})", "Next", 6);
            if (text is null)
            {
                return;
            }

            if (!Numbers.TryParse(text, out qty) || qty <= 0 || qty > row.Line.Quantity)
            {
                ErrorMessage = $"Enter 1 to {Numbers.Quantity(row.Line.Quantity)}.";
                return;
            }
        }

        var reason = await _navigator.PromptAsync($"Cancel {row.Line.Name}", "Reason (e.g. customer changed mind, wrong order)", "Cancel item", 200);
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var orderId = _order.Id;
        var width = _printerSettings.Get().PaperWidth;
        var result = await RunAsync((sp, approvalId) => sp.GetRequiredService<OpenOrderHandler>()
            .CancelLineAsync(new CancelOrderLineCommand(orderId, lineId, qty, reason, approvalId), width));
        if (result?.Order is null)
        {
            return;
        }

        await LoadOrderAsync(result.Order);
        await PrintTicketsAsync(result.Tickets, "Cancel sent to the kitchen");
    }

    /// <summary>Moves the selected item (with its add-ons) to another open order or a new one.</summary>
    [RelayCommand]
    private async Task MoveSelectedAsync()
    {
        if (_order is null || Selected is not { } row)
        {
            return;
        }

        if (_orderDirty && await SaveOrderCoreAsync() is null)
        {
            return;
        }

        var index = row.Index;
        if (index >= _lines.Count || _lines[index].OrderLineId is not { } lineId || _lines[index].AddOnOf is not null)
        {
            return;
        }

        var from = _order;
        var others = (await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>().ListAsync()))?.Where(r => r.Id != from.Id).ToList();
        if (others is null)
        {
            return;
        }

        const string newOrder = "New order…";
        var labels = others.Select(o => o.Label).Append(newOrder).ToList();
        var pick = await _navigator.ChooseAsync($"Move {row.Line.Name} to", labels);
        if (pick is null)
        {
            return;
        }

        Guid? into = null;
        string? newName = null;
        if (pick == newOrder)
        {
            newName = await _navigator.PromptAsync("New order", "Customer's name or a marker (optional)", "Move", 40);
            if (newName is null)
            {
                return;
            }
        }
        else
        {
            into = others[labels.IndexOf(pick)].Id;
        }

        var view = await RunAsync((sp, approvalId) => sp.GetRequiredService<OpenOrderHandler>()
            .MoveLineAsync(new MoveOrderLineCommand(from.Id, lineId, into, newName, approvalId)));
        if (view is not null)
        {
            await LoadOrderAsync(view);
            Notify.Show(NoticeKind.Success, $"{row.Line.Name} moved to {(pick == newOrder ? "a new order" : pick)}.");
        }
    }
}
