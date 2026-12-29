using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Sales;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>One button of the choices panel ("Large ₱109", "Iced tea included", "No onion").</summary>
public sealed partial class PickOptionRow(PickSection section, PickOption option) : ObservableObject
{
    public PickSection Section { get; } = section;

    public PickOption Option { get; } = option;

    public string Title => Option.Name;

    public string? PriceText => Option.Unavailable ? "sold out"
        : Option.Price is not { } p ? null
        : Section.Kind == PickKind.Size ? Numbers.Money(p)
        : p == 0 ? "included" : p > 0 ? $"+{Numbers.Money(p)}" : $"−{Numbers.Money(-p)}";

    public bool HasPrice => PriceText is not null;

    public double RowOpacity => Option.Unavailable ? 0.45 : 1.0;

    public string Spoken => PriceText is null ? Title : $"{Title}, {PriceText}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = section.IsPicked(option);
}

/// <summary>One row of the choices panel with its state in words.</summary>
public sealed partial class PickSectionRow : ObservableObject
{
    public PickSectionRow(PickSection section)
    {
        Section = section;
        Options = section.Options.Select(o => new PickOptionRow(section, o)).ToList();
        Refresh();
    }

    public PickSection Section { get; }

    public string Title => Section.Name;

    public IReadOnlyList<PickOptionRow> Options { get; }

    [ObservableProperty]
    public partial string StateText { get; set; } = string.Empty;

    /// <summary>Something is picked (green words).</summary>
    [ObservableProperty]
    public partial bool IsPicked { get; set; }

    /// <summary>A choice is still needed (orange words).</summary>
    [ObservableProperty]
    public partial bool IsMissing { get; set; }

    public void Refresh()
    {
        foreach (var o in Options)
        {
            o.IsSelected = Section.IsPicked(o.Option);
        }

        IsPicked = Section.Picked.Count > 0;
        IsMissing = !Section.IsComplete;
        StateText = IsMissing ? Section.Min == 1 ? "pick one" : $"pick {Section.Min}"
            : IsPicked ? "✓ picked"
            : Section.Max > 1 ? $"optional, up to {Section.Max}" : "optional";
    }
}

/// <summary>One item of the order with everything that belongs to it.</summary>
public sealed record FastLineRow(CartLineRow Line, string Quantity, string Title, string? Detail, string? Extra, string NetText)
{
    public bool HasDetail => Detail is not null;

    public bool HasExtra => Extra is not null;
}

/// <summary>
/// The fast order screen (docs/SPRINT-12.md §2 and 3): the owner's menu board, one panel for size, meal and changes, pay first,
/// a large order number, and the kitchen ticket by itself. Payment, SC/PWD, hold and customers are the till's own.
/// </summary>
public sealed partial class TillViewModel
{
    private const string PesoDiscount = "Discount in pesos";
    private const string PercentDiscount = "Discount in percent";
    private const string NoDiscount = "Remove the discount";
    private const string SpecialDiscountLabel = "SC / PWD and other special discounts";
    private const string AnotherPerson = "Add another SC / PWD person";
    private const string NoSpecialDiscount = "Remove the SC / PWD discount";

    private bool _fastMode;
    private Guid? _boardCategoryId;
    private IReadOnlyList<BoardCategoryView> _board = [];
    private ItemPicker? _picker;
    private int? _pickerLine;

    /// <summary>Opens this till as the fast order screen. Called by the page before loading.</summary>
    public void SetFastMode()
    {
        _fastMode = true;
        PageTitle = "Fast food & café";
    }

    /// <summary>Dine-in, take-out or delivery is part of the sale (Carinderia and fast orders).</summary>
    private bool UsesOrderType => FoodEnabled || _fastMode;

    public ObservableCollection<PickSectionRow> PickSections { get; } = [];

    public ObservableCollection<FastLineRow> FastLines { get; } = [];

    public bool ShowChoices => Panel == TillPanel.Choices;

    /// <summary>The board and the categories stay on screen while choosing, paying or looking at held orders is not going on.</summary>
    public bool CanUseBoard => Panel is TillPanel.Tiles or TillPanel.Choices or TillPanel.Held or TillPanel.Waiting;

    public bool CanPayFast => (Panel is TillPanel.Tiles or TillPanel.Held or TillPanel.Waiting) && HasLines;

    /// <summary>"Order A27": the number this order gets when it is paid.</summary>
    [ObservableProperty]
    public partial string FastOrderTitle { get; set; } = "New order";

    public string PayText => $"Pay {TotalText}";

    [ObservableProperty]
    public partial string ReadyListText { get; set; } = "Ready list";

    /// <summary>The order type in words, on the order card.</summary>
    public string OrderTypeText => CurrentOrderType switch
    {
        OrderType.TakeOut => "Take-out",
        OrderType.Delivery => ChannelText.Length > 0 ? ChannelText : "Delivery",
        _ => "Dine-in",
    };

    [ObservableProperty]
    public partial string FastCountText { get; set; } = "No items yet";

    [ObservableProperty]
    public partial string VatText { get; set; } = Numbers.Money(0);

    /// <summary>Discounts on this order in words; hidden when there are none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFastDiscount))]
    public partial string? FastDiscountText { get; set; }

    public bool HasFastDiscount => FastDiscountText is not null;

    /// <summary>The board has no items yet, with what to do about it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBoardNote))]
    public partial string? BoardNote { get; set; }

    public bool HasBoardNote => BoardNote is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSetUp))]
    public partial bool CanArrange { get; set; }

    /// <summary>A phone has no room for it beside the order types; there it is in Manage, under Settings of the service.</summary>
    public bool ShowSetUp => CanArrange && DeviceInfo.Idiom != DeviceIdiom.Phone;

    /// <summary>Handheld: the order is open over the board.</summary>
    [ObservableProperty]
    public partial bool OrderOpen { get; set; }

    [ObservableProperty]
    public partial string PickerTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PickerNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PickerQuantity { get; set; } = "1";

    [ObservableProperty]
    public partial string PickerAddText { get; set; } = string.Empty;

    /// <summary>The panel changes an item that is already in the order.</summary>
    [ObservableProperty]
    public partial bool PickerIsEdit { get; set; }

    /// <summary>The paid order's number, shown large ("A27").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDoneCode))]
    public partial string? DoneCode { get; set; }

    public bool HasDoneCode => DoneCode is not null;

    /// <summary>The kitchen ticket on screen when no printer took it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDoneTicket))]
    public partial string? DoneTicketText { get; set; }

    public bool HasDoneTicket => DoneTicketText is not null;

    [ObservableProperty]
    public partial string? DoneTicketNote { get; set; }

    partial void OnCurrentOrderTypeChanged(OrderType value) => OnPropertyChanged(nameof(OrderTypeText));

    partial void OnChannelTextChanged(string value) => OnPropertyChanged(nameof(OrderTypeText));

    partial void OnTotalTextChanged(string value) => OnPropertyChanged(nameof(PayText));

    partial void OnPanelChanged(TillPanel value)
    {
        if (value is TillPanel.Payment or TillPanel.Done or TillPanel.Choices)
        {
            OrderOpen = false; // the panel being used is behind the open order on a handheld
        }
    }

    // ---- Board ----
    private async Task LoadBoardAsync()
    {
        var (loaded, error) = await Runner.RunAsync(async (sp, _) =>
        {
            var orders = sp.GetRequiredService<OpenOrderHandler>();
            var actor = sp.GetRequiredService<ICurrentSession>().Current;
            return (Board: await sp.GetRequiredService<FastFoodHandler>().BoardAsync(), Next: await orders.NextCodeAsync(),
                Waiting: (await orders.ReadyListAsync()).Waiting, CanArrange: actor?.Has(Permissions.FoodSettingsEdit) == true);
        });
        if (error is not null || loaded.Board is null)
        {
            ErrorMessage = error;
            return;
        }

        _board = loaded.Board.Categories;
        CanArrange = loaded.CanArrange;
        FastOrderTitle = $"Order {loaded.Next}";
        ReadyListText = loaded.Waiting == 0 ? "Ready list" : $"Ready list · {loaded.Waiting}";
        if (_board.All(c => c.Id != _boardCategoryId))
        {
            _boardCategoryId = _board.Count == 0 ? null : _board[0].Id;
        }

        Categories.Clear();
        foreach (var c in _board)
        {
            Categories.Add(new ChipRow(c.Id, c.Name, c.Id == _boardCategoryId));
        }

        ShowBoardCategory();
        await RefreshWaitingAsync();
        BoardNote = _board.Any(c => c.Tiles.Count > 0) ? null
            : CanArrange ? "No menu items yet. Add products of the type Menu item in Products, then arrange this screen in Fast food & café › Settings › Menu board."
            : "No menu items yet. The owner or a manager adds them in Products.";
    }

    private void ShowBoardCategory()
    {
        Tiles.Clear();
        foreach (var t in _board.FirstOrDefault(c => c.Id == _boardCategoryId)?.Tiles ?? [])
        {
            Tiles.Add(new TileRow(t, _photos.PathFor(t.ImageFile)));
        }
    }

    [RelayCommand]
    private void SelectBoardCategory(ChipRow? chip)
    {
        if (chip is null || !CanUseBoard)
        {
            return;
        }

        foreach (var c in Categories)
        {
            c.IsSelected = c == chip;
        }

        _boardCategoryId = chip.Id;
        ClosePicker();
        ShowBoardCategory();
    }

    [RelayCommand]
    private Task OpenReadyListAsync() => _navigator.GoToAsync(Routes.ReadyList);

    [RelayCommand]
    private Task OpenFastSetupAsync() => _navigator.GoToAsync(Routes.FastSetup);

    [RelayCommand]
    private void ToggleOrder() => OrderOpen = !OrderOpen;

    // ---- Choices ----
    private async Task OpenPickerAsync(Guid productId, int? line)
    {
        var view = await RunAsync((sp, _) => sp.GetRequiredService<FastFoodHandler>().ChoicesForAsync(productId));
        if (view is null)
        {
            return;
        }

        var picker = new ItemPicker(view);
        if (line is { } index)
        {
            picker.Load(_lines, index);
        }

        Selected = line is { } at && at < Lines.Count ? Lines[at] : null; // SC/PWD ticks work on the selected item

        _picker = picker;
        _pickerLine = line;
        PickerIsEdit = line is not null;
        PickerTitle = view.Name;
        PickerNote = picker.Note ?? string.Empty;
        ShowPicker(rebuild: true);
        Panel = TillPanel.Choices;
    }

    private void ShowPicker(bool rebuild)
    {
        if (_picker is not { } p)
        {
            return;
        }

        if (rebuild)
        {
            PickSections.Clear();
            foreach (var s in p.Sections)
            {
                PickSections.Add(new PickSectionRow(s));
            }
        }
        else
        {
            foreach (var s in PickSections)
            {
                s.Refresh();
            }
        }

        PickerQuantity = Numbers.Quantity(p.Quantity);
        PickerAddText = $"{(PickerIsEdit ? "Save changes" : "Add to order")} · {Numbers.Money(p.Total)}";
    }

    [RelayCommand]
    private void Pick(PickOptionRow? row)
    {
        if (row is null || _picker is not { } p)
        {
            return;
        }

        ErrorMessage = null;
        try
        {
            p.Toggle(row.Section, row.Option);
        }
        catch (ValidationException ex)
        {
            ErrorMessage = ex.Message;
            return;
        }

        ShowPicker(rebuild: row.Section.Kind == PickKind.Meal); // a meal brings its own rows
    }

    [RelayCommand]
    private void PickerPlus()
    {
        _picker?.SetQuantity(_picker.Quantity + 1);
        ShowPicker(rebuild: false);
    }

    [RelayCommand]
    private void PickerMinus()
    {
        _picker?.SetQuantity(_picker.Quantity - 1);
        ShowPicker(rebuild: false);
    }

    [RelayCommand]
    private async Task ConfirmPickAsync()
    {
        if (_picker is not { } p)
        {
            return;
        }

        p.Note = PickerNote;
        if (p.Missing is { } missing)
        {
            ErrorMessage = missing;
            return;
        }

        if (p.FullNote is { Length: > SaleLine.NoteMaxLength })
        {
            ErrorMessage = $"The changes and the note together are at most {SaleLine.NoteMaxLength} letters.";
            return;
        }

        var line = _pickerLine;
        await ChangeAsync(lines =>
        {
            p.Apply(lines, line);
            return null;
        });
        if (ErrorMessage is null)
        {
            ClosePicker();
        }
    }

    [RelayCommand]
    private void CancelPick()
    {
        ErrorMessage = null;
        ClosePicker();
    }

    private void ClosePicker()
    {
        _picker = null;
        _pickerLine = null;
        Selected = null;
        PickSections.Clear();
        if (Panel == TillPanel.Choices)
        {
            Panel = TillPanel.Tiles;
        }
    }

    /// <summary>Tapping an item in the order opens the same panel with its choices.</summary>
    [RelayCommand]
    private Task OpenFastLineAsync(FastLineRow? row) =>
        row is null || !CanUseBoard || row.Line.Index >= _lines.Count ? Task.CompletedTask : OpenPickerAsync(row.Line.Line.ProductId, row.Line.Index);

    [RelayCommand]
    private async Task RemovePickAsync()
    {
        if (_pickerLine is not { } index)
        {
            return;
        }

        await ChangeAsync(lines =>
        {
            RemoveLine(lines, index);
            return null;
        });
        if (ErrorMessage is null)
        {
            ClosePicker();
        }
    }

    /// <summary>Carinderia: an item sold by size asks for the size first; its add-ons follow as usual.</summary>
    private async Task AskSizeAsync(TillTile tile)
    {
        var view = await RunAsync((sp, _) => sp.GetRequiredService<FastFoodHandler>().ChoicesForAsync(tile.ProductId, withMeals: false));
        var sizes = view?.Sizes.Where(s => s.Price is not null).ToList();
        if (sizes is null or { Count: 0 })
        {
            return;
        }

        var labels = sizes.Select(s => $"{s.Name} · {Numbers.Money(s.Price ?? 0)}").ToList();
        var pick = await _navigator.ChooseAsync(tile.Name, labels);
        if (pick is null)
        {
            return;
        }

        var size = sizes[labels.IndexOf(pick)];
        await (tile.HasAddOns && FoodEnabled
            ? OpenAddOnsAsync(tile with { UnitId = size.UnitId, Name = $"{tile.Name} ({size.Name})", Price = size.Price, HasSizes = false })
            : AddAsync(tile.ProductId, size.UnitId));
    }

    // ---- The order card ----
    private void ShowFastLines(PricedCart priced)
    {
        FastLines.Clear();
        foreach (var row in Lines.Where(l => l.Line.AddOnOf is null))
        {
            var l = row.Line;
            var children = priced.Lines.Where(c => c.AddOnOf == l.Index).ToList();
            var with = children.Select(c => c.Name).Concat(l.Note is null ? [] : [l.Note]).ToList();
            var special = l.SpecialDiscount + children.Sum(c => c.SpecialDiscount) + l.VatExemption + children.Sum(c => c.VatExemption);
            var notes = new List<string>();
            if (l.Discount > 0)
            {
                notes.Add($"less {Numbers.Money(l.Discount)}");
            }

            if (special > 0)
            {
                notes.Add($"special discount {Numbers.Money(special)}");
            }

            if (LineNote(l.Index) is { } note)
            {
                notes.Add(note);
            }

            if (l.StockWarning is { } warning)
            {
                notes.Add(warning);
            }

            FastLines.Add(new FastLineRow(row, Numbers.Quantity(l.Quantity), l.MealName is null ? l.Name : $"{l.Name} · {l.MealName}",
                with.Count == 0 ? null : string.Join(", ", with), notes.Count == 0 ? null : string.Join(" · ", notes),
                Numbers.Money(l.Net + children.Sum(c => c.Net))));
        }

        var count = priced.Lines.Where(l => l.AddOnOf is null).Sum(l => l.Quantity);
        FastCountText = count == 0 ? "No items yet" : $"{Numbers.Quantity(count)} item{(count == 1 ? string.Empty : "s")} · tap to view";
        VatText = Numbers.Money(priced.Vat);
        var parts = new List<string>();
        if (priced.LineDiscounts + priced.SaleDiscount > 0)
        {
            parts.Add($"Discount {Numbers.Money(priced.LineDiscounts + priced.SaleDiscount)}");
        }

        if (_special is not null)
        {
            parts.Add(SpecialSummary(priced));
        }

        if (priced.MaxDiscountPercent > priced.DiscountLimitPercent)
        {
            parts.Add($"over {Numbers.Quantity(priced.DiscountLimitPercent)}%: a manager approves");
        }

        FastDiscountText = parts.Count == 0 ? null : string.Join(" · ", parts);
        OnPropertyChanged(nameof(CanPayFast));
    }

    private void ResetFast()
    {
        _selfOrderId = null;
        FastLines.Clear();
        FastCountText = "No items yet";
        VatText = Numbers.Money(0);
        FastDiscountText = null;
        OrderOpen = false;
        ClosePicker();
        OnPropertyChanged(nameof(CanPayFast));
    }

    [RelayCommand]
    private async Task FastDiscountAsync()
    {
        if (_lines.Count == 0)
        {
            ErrorMessage = "Add the items first, then the discount.";
            return;
        }

        var options = new List<string> { PesoDiscount, PercentDiscount };
        if (!string.IsNullOrWhiteSpace(SaleDiscountText))
        {
            options.Add(NoDiscount);
        }

        if (HasSpecial)
        {
            if (CanAddBeneficiary)
            {
                options.Add(AnotherPerson);
            }

            options.Add(NoSpecialDiscount);
        }
        else
        {
            options.Insert(0, SpecialDiscountLabel);
        }

        switch (await _navigator.ChooseAsync("Discount", options))
        {
            case SpecialDiscountLabel:
                await SpecialDiscountAsync();
                break;
            case AnotherPerson:
                await AddBeneficiaryAsync();
                break;
            case NoSpecialDiscount:
                await ClearSpecialAsync();
                break;
            case NoDiscount:
                SaleDiscountText = string.Empty;
                await ApplySaleDiscountAsync();
                break;
            case PesoDiscount:
                await AskDiscountAsync(percent: false);
                break;
            case PercentDiscount:
                await AskDiscountAsync(percent: true);
                break;
            default:
                break;
        }
    }

    private async Task AskDiscountAsync(bool percent)
    {
        var text = await _navigator.PromptAsync("Discount", percent ? "Percent off the whole order, e.g. 10" : "Pesos off the whole order, e.g. 20", "Apply", 10);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var (oldText, oldPercent) = (SaleDiscountText, SaleDiscountPercent);
        SaleDiscountText = text.Trim();
        SaleDiscountPercent = percent;
        await ApplySaleDiscountAsync();
        if (HasError)
        {
            SaleDiscountText = oldText; // refused: the order keeps the discount it had
            SaleDiscountPercent = oldPercent;
        }
    }

    /// <summary>The things a cashier needs now and then, out of the way of the order.</summary>
    [RelayCommand]
    private async Task FastMoreAsync()
    {
        const string held = "Held orders", name = "Customer's name on the order", utang = "Customer for utang", noCustomer = "Take the customer off",
            clear = "Clear this order", drawer = "Cash drawer", sales = "Sales";
        var options = new List<string> { held };
        if (HasLines)
        {
            options.AddRange([name, HasCustomer ? noCustomer : utang, clear]);
        }

        options.AddRange([drawer, sales]);
        switch (await _navigator.ChooseAsync("More", options))
        {
            case held:
                ClosePicker();
                await ShowHeldAsync();
                break;
            case name:
                if (await _navigator.PromptAsync("Customer's name", "Printed on the kitchen ticket and shown on the ready list", "OK", 40) is { } typed)
                {
                    CustomerName = typed.Trim();
                }

                break;
            case utang:
                await FindFastCustomerAsync();
                break;
            case noCustomer:
                ClearCustomer();
                CustomerName = string.Empty;
                break;
            case clear:
                await ClearAsync();
                break;
            case drawer:
                await OpenDrawerScreenAsync();
                break;
            case sales:
                await OpenSalesAsync();
                break;
            default:
                break;
        }
    }

    private async Task FindFastCustomerAsync()
    {
        var text = await _navigator.PromptAsync("Customer for utang", "Name, code or phone number", "Find", 100);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var found = await RunAsync((sp, _) => sp.GetRequiredService<CustomerHandler>().SearchAsync(text));
        if (found is null)
        {
            return;
        }

        if (found.Count == 0)
        {
            ErrorMessage = $"No customer found for \"{text.Trim()}\". Add them in Customers.";
            return;
        }

        var labels = found.Select(c => $"{c.Name} ({c.Code})").ToList();
        if (await _navigator.ChooseAsync("Choose the customer", labels) is { } pick)
        {
            PickCustomer(found[labels.IndexOf(pick)]);
        }
    }

    /// <summary>After payment: the number large on screen and the kitchen ticket printed without another tap.</summary>
    private async Task ShowFastDoneAsync(CompleteSaleResult result)
    {
        DoneCode = result.OrderCode;
        DoneTicketText = DoneTicketNote = null;
        if (result.KitchenTickets is not { Count: > 0 } tickets)
        {
            return;
        }

        var (shown, failed) = await SendTicketsAsync(tickets);
        if (shown.Count > 0)
        {
            DoneTicketNote = failed.Count > 0
                ? $"The printer for {string.Join(", ", failed)} did not respond. Tell the kitchen now, then check the printer. The ready list can print the ticket again."
                : "No kitchen printer is set up on this device, so the ticket is shown here.";
            DoneTicketText = string.Join("\n\n", shown);
        }
    }

    private void ClearFastDone() => DoneCode = DoneTicketText = DoneTicketNote = null;

}
