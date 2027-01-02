using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel.Communication;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.App.ViewModels;

/// <summary>One item of a QR order.</summary>
public sealed record StoreOrderLineRow(StoreOrderDeskLine Line, string? PhotoPath)
{
    public bool HasPhoto => PhotoPath is not null;

    public bool HasNoPhoto => PhotoPath is null;

    public string Initials => string.Concat(Line.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    /// <summary>The stock stands right behind it.</summary>
    public string Price => $"{Line.Price} · ";

    public string AmountText => Numbers.Money(Line.Amount);
}

/// <summary>One QR order (docs/SPRINT-48.md): accept and hold it, say what is not available, or take the payment when the customer is here.</summary>
public sealed partial class StoreOrderViewModel(
    CommandRunner runner,
    INavigator navigator,
    IProductPhotoStore photos,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<StoreOrderViewModel> logger) : PageViewModel(runner)
{
    private Guid? _id;

    public ObservableCollection<StoreOrderLineRow> Lines { get; } = [];

    /// <summary>"What is not available?": every item, to be ticked.</summary>
    public ObservableCollection<SelectableItem> Missing { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpened), nameof(NothingOpened), nameof(PageTitle), nameof(Name), nameof(Code), nameof(PickUp), nameof(IsNew), nameof(IsHeld), nameof(IsEnded), nameof(StateText), nameof(TotalText),
        nameof(AcceptNote), nameof(HasMobile), nameof(CanCall), nameof(TakePaymentText), nameof(ShowActions), nameof(MissingTitle), nameof(MissingNote))]
    public partial StoreOrderDetails? Order { get; set; }

    public bool IsOpened => Order is not null;

    public bool NothingOpened => Order is null;

    public string PageTitle => Order?.Row.Status switch
    {
        null => "QR order",
        StoreOrderStatus.New => "New order",
        StoreOrderStatus.Held => "Held order",
        _ => "Finished order",
    };

    public string Code => Order?.Row.Code ?? string.Empty;

    public string Name => Order?.Row.Name ?? string.Empty;

    public string PickUp => Order is null ? string.Empty : Order.Row.PickUp.Replace("Pick-up ", "Pick-up today, ", StringComparison.Ordinal) + (Order.Mobile is { } m ? $" · {m}" : string.Empty);

    public bool IsNew => Order?.Row.Status == StoreOrderStatus.New;

    public bool IsHeld => Order?.Row.Status == StoreOrderStatus.Held;

    public bool IsEnded => Order is not null && !IsNew && !IsHeld;

    public string StateText => IsHeld ? $"Held until {Order!.HoldUntil} today" : Order?.Row.Note ?? string.Empty;

    public string TotalText => Numbers.Money(Order?.Row.Total ?? 0);

    public string AcceptNote => Order is null ? string.Empty : $"If you accept, these items are held until {Order.HoldUntil}. {Name} pays at pick-up.";

    public bool HasMobile => Order?.Mobile is not null;

    public bool CanCall => HasMobile && DeviceInfo.Idiom != DeviceIdiom.Desktop && PhoneDialer.Default.IsSupported;

    public string TakePaymentText => $"{Name} is here: take payment";

    public bool ShowActions => IsOpened && !AsksMissing;

    public string MissingTitle => $"Order {Code}, {Name}";

    public string MissingNote => $"{Name} sees which item is not available and can send the order again without it.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    public partial bool AsksMissing { get; set; }

    [ObservableProperty]
    public partial bool WholeOrder { get; set; }

    partial void OnWholeOrderChanged(bool value)
    {
        foreach (var item in Missing)
        {
            item.IsSelected = value;
        }
    }

    public Task LoadAsync(Guid? id)
    {
        if (_id != id)
        {
            AsksMissing = false;
            ErrorMessage = null;
        }

        _id = id;
        return ReloadAsync();
    }

    /// <summary>Also when something changed elsewhere, such as the customer cancelling it.</summary>
    public async Task ReloadAsync()
    {
        if (_id is not { } id)
        {
            Order = null;
            Lines.Clear();
            return;
        }

        var (order, error) = await Runner.ReadAsync(sp => sp.GetRequiredService<StoreOrderDesk>().GetAsync(id));
        if (id != _id)
        {
            return; // another one was opened meanwhile
        }

        if (order is null)
        {
            ErrorMessage = error;
            return;
        }

        if (order.Row.Status != StoreOrderStatus.New)
        {
            AsksMissing = false;
        }

        Order = order;
        var fresh = order.Lines.Select(l => new StoreOrderLineRow(l, photos.PathFor(l.Photo))).ToList();
        if (!fresh.SequenceEqual(Lines))
        {
            Lines.Clear();
            foreach (var line in fresh)
            {
                Lines.Add(line);
            }
        }
    }

    [RelayCommand]
    private void Call()
    {
        if (Order?.Mobile is { } number)
        {
            try
            {
                PhoneDialer.Default.Open(number);
            }
            catch (Exception ex) when (ex is FeatureNotSupportedException or ArgumentException)
            {
                logger.LogInformation(ex, "The dialler could not be opened");
                ErrorMessage = $"This device can't call. The number is {number}.";
            }
        }
    }

    [RelayCommand]
    private async Task AcceptAsync()
    {
        if (_id is { } id && await RunAsync((sp, _) => sp.GetRequiredService<StoreOrderDesk>().AcceptAsync(id)))
        {
            await ReloadAsync();
            Notify.Show(NoticeKind.Success, $"{Name} sees it now. Set the items aside.", $"Order {Code} is held until {Order?.HoldUntil}");
        }
        else
        {
            await ReloadButKeepErrorAsync();
        }
    }

    [RelayCommand]
    private void AskMissing()
    {
        WholeOrder = false;
        Missing.Clear();
        foreach (var line in Order?.Lines ?? [])
        {
            Missing.Add(new SelectableItem(Guid.Empty, $"{line.Index}", line.Name, null, line.IsShort));
        }

        ErrorMessage = null;
        AsksMissing = true;
    }

    /// <param name="item">Null = the whole order.</param>
    [RelayCommand]
    private void ToggleMissing(SelectableItem? item)
    {
        if (item is null)
        {
            WholeOrder = !WholeOrder;
        }
        else
        {
            item.IsSelected = !item.IsSelected;
        }
    }

    [RelayCommand]
    private void CloseMissing() => AsksMissing = false;

    [RelayCommand]
    private async Task TellCustomerAsync()
    {
        var lines = Missing.Where(m => m.IsSelected).Select(m => int.Parse(m.Key, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (lines.Count == 0)
        {
            ErrorMessage = "Tick what is not available.";
            return;
        }

        if (_id is { } id && await RunAsync((sp, _) => sp.GetRequiredService<StoreOrderDesk>().RefuseAsync(id, lines)))
        {
            AsksMissing = false;
            Notify.Show(NoticeKind.Success, $"{Name} sees what is not available.", $"Order {Code} is not accepted");
            await ReloadAsync();
        }
        else
        {
            await ReloadButKeepErrorAsync();
        }
    }

    [RelayCommand]
    private async Task ReleaseAsync()
    {
        if (_id is { } id && await navigator.ConfirmAsync($"Stop holding order {Code}?", $"The items go back on sale, and {Name} sees that the order is no longer held.", "Stop holding", "Keep holding")
            && await RunAsync((sp, _) => sp.GetRequiredService<StoreOrderDesk>().ReleaseAsync(id)))
        {
            await ReloadAsync();
        }
    }

    [RelayCommand]
    private Task TakePaymentAsync() => _id is { } id
        ? navigator.GoToAsync(Routes.Till, AreaQuery.With(Domain.Catalog.BusinessArea.Store, (Routes.StoreOrderParameter, id)))
        : Task.CompletedTask;

    [RelayCommand]
    private async Task PrintListAsync()
    {
        var width = printerSettings.Get().PaperWidth;
        if (_id is { } id && await RunAsync((sp, _) => sp.GetRequiredService<StoreOrderDesk>().PickListAsync(id, width)) is { } list)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, list, openDrawer: false);
        }
    }

    private async Task ReloadButKeepErrorAsync()
    {
        var message = ErrorMessage;
        await ReloadAsync();
        ErrorMessage = message;
    }
}
