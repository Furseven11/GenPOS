using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>One choice in the add-on panel (Plain rice ₱15, Coke included, Spicy).</summary>
public sealed partial class AddOnChoiceRow(AddOnChoiceView choice) : ObservableObject
{
    public AddOnChoiceView Choice { get; } = choice;

    public string Title => Choice.ProductId is null
        ? Choice.Name
        : Choice.Price == 0 ? $"{Choice.Name} (included)" : $"{Choice.Name} +{Numbers.Money(Choice.Price)}";

    public bool IsEnabled => !Choice.Unavailable;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>One add-on group in the add-on panel.</summary>
public sealed class AddOnGroupRow(AddOnGroupView group)
{
    public AddOnGroupView Group { get; } = group;

    public string Title => Group.MinChoices > 0
        ? $"{Group.Name} · pick {(Group.MinChoices == Group.MaxChoices ? Group.MinChoices.ToString(System.Globalization.CultureInfo.CurrentCulture) : $"{Group.MinChoices}–{Group.MaxChoices}")}"
        : Group.MaxChoices == 1 ? $"{Group.Name} · optional, pick one" : $"{Group.Name} · optional, up to {Group.MaxChoices}";

    public ObservableCollection<AddOnChoiceRow> Choices { get; } = new(group.Choices.Select(c => new AddOnChoiceRow(c)));
}

/// <summary>
/// Carinderia and restaurant parts of the till (Sprint 08e): Dine-in / Take-out, the Menu chip, sold-out tiles, the
/// add-on panel (rice, sauces, set-meal choices), notes on items and the take-out container charge.
/// </summary>
public sealed partial class TillViewModel
{
    /// <summary>Chip id that stands for "Menu: available dishes only".</summary>
    private static readonly Guid MenuChipId = new("00000000-0000-0000-0000-0000000000ed");

    private FoodSettings _food = FoodSettings.Default;
    private bool _menuOnly;
    private bool _containerRemoved;
    private TillTile? _addOnTile;

    public ObservableCollection<AddOnGroupRow> AddOnGroups { get; } = [];

    /// <summary>The food screens are on (Settings › Carinderia and restaurant).</summary>
    [ObservableProperty]
    public partial bool FoodEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDineIn), nameof(IsTakeOut), nameof(IsDelivery))]
    public partial OrderType CurrentOrderType { get; set; } = OrderType.DineIn;

    public bool IsDelivery => CurrentOrderType == OrderType.Delivery;

    // ---- Delivery channels (Sprint 08e Step 4) ----
    private Guid? _channelId;
    private string? _channelOrderId;

    /// <summary>Delivery shows when at least one delivery channel is switched on in the food settings.</summary>
    public bool HasChannels => FoodEnabled && _food.ChannelList.Any(c => c.Active);

    /// <summary>"GrabFood #GF-123" on a delivery sale; empty otherwise.</summary>
    [ObservableProperty]
    public partial string ChannelText { get; set; } = string.Empty;

    private DeliveryChannel? CurrentChannel =>
        CurrentOrderType == OrderType.Delivery && _channelId is { } id ? _food.ChannelList.FirstOrDefault(c => c.Id == id) : null;

    private void SetChannel(Guid? channelId, string? orderId)
    {
        _channelId = channelId;
        _channelOrderId = string.IsNullOrWhiteSpace(orderId) ? null : orderId.Trim();
        var name = channelId is { } id ? _food.ChannelList.FirstOrDefault(c => c.Id == id)?.Name : null;
        ChannelText = CurrentOrderType != OrderType.Delivery ? string.Empty
            : name is null ? "Delivery, no channel"
            : _channelOrderId is null ? name : $"{name} #{_channelOrderId}";
    }

    /// <summary>Asks for the delivery channel and the app's order number. False when the cashier cancels.</summary>
    private async Task<bool> AskChannelAsync()
    {
        const string none = "No channel (own delivery, store prices)";
        var channels = _food.ChannelList.Where(c => c.Active).ToList();
        var pick = await _navigator.ChooseAsync("Delivery channel", [.. channels.Select(c => c.Name), none]);
        if (pick is null)
        {
            return false;
        }

        var channel = channels.FirstOrDefault(c => c.Name == pick);
        string? orderId = null;
        if (channel is not null)
        {
            orderId = await _navigator.PromptAsync(channel.Name, $"Order number from {channel.Name} (optional; it prints on the receipt).", "OK",
                Sale.ChannelOrderIdMaxLength);
        }

        CurrentOrderType = OrderType.Delivery;
        SetChannel(channel?.Id, orderId);
        return true;
    }

    public bool IsDineIn => CurrentOrderType == OrderType.DineIn;

    public bool IsTakeOut => CurrentOrderType == OrderType.TakeOut;

    public bool ShowAddOns => Panel == TillPanel.AddOns;

    [ObservableProperty]
    public partial string AddOnTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AddOnNote { get; set; } = string.Empty;

    /// <summary>Note on the selected cart line ("walang sibuyas").</summary>
    [ObservableProperty]
    public partial string EditNote { get; set; } = string.Empty;

    private async Task LoadFoodAsync()
    {
        var (food, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<FoodHandler>().GetSettingsAsync());
        var wasEnabled = FoodEnabled;
        _food = food ?? FoodSettings.Default;
        FoodEnabled = _food.Enabled;
        OnPropertyChanged(nameof(TipsOn));
        OnPropertyChanged(nameof(HasChannels));
        KitchenTicketsOn = _food.KitchenTickets;
        if (FoodEnabled && (!wasEnabled || _lines.Count == 0))
        {
            CurrentOrderType = _food.DefaultOrderType;
        }

        if (!FoodEnabled && _menuOnly)
        {
            _menuOnly = false;
        }

        await LoadContainerUnitAsync();
    }

    /// <summary>Adds or removes the "Menu" chip (second, after "All") as food service is switched on or off.</summary>
    private void SyncMenuChip()
    {
        var chip = Categories.FirstOrDefault(c => c.Id == MenuChipId);
        if (FoodEnabled && chip is null && Categories.Count > 0)
        {
            Categories.Insert(1, new ChipRow(MenuChipId, "Menu", false));
        }
        else if (!FoodEnabled && chip is not null)
        {
            Categories.Remove(chip);
            if (chip.IsSelected)
            {
                Categories[0].IsSelected = true;
                _ = LoadTilesAsync();
            }
        }
    }

    private void ResetFood()
    {
        ResetOrderLink();
        _containerRemoved = false;
        CurrentOrderType = _food.Enabled ? _food.DefaultOrderType : OrderType.DineIn;
        SetChannel(null, null);
        EditNote = string.Empty;
    }

    [RelayCommand]
    private async Task SetOrderTypeAsync(string? type)
    {
        if (type == "Delivery")
        {
            if (!await AskChannelAsync())
            {
                return;
            }
        }
        else
        {
            CurrentOrderType = type == "TakeOut" ? OrderType.TakeOut : OrderType.DineIn;
            SetChannel(null, null);
        }

        if (_lines.Count == 0)
        {
            return;
        }

        await ChangeAsync(lines =>
        {
            EnsureContainer(lines);
            return Selected?.Index;
        });
    }

    [RelayCommand]
    private Task OpenTodaysMenuAsync() => _navigator.GoToAsync(Routes.TodaysMenu);

    // ---- Add-on panel ----
    private async Task OpenAddOnsAsync(TillTile tile)
    {
        var groups = await RunAsync((sp, _) => sp.GetRequiredService<TillService>().AddOnsForAsync(tile.ProductId));
        if (groups is null)
        {
            return;
        }

        if (groups.Count == 0)
        {
            await AddAsync(tile.ProductId, tile.UnitId);
            return;
        }

        _addOnTile = tile;
        AddOnTitle = $"{tile.Name} · {Numbers.Money(tile.Price)}";
        AddOnNote = string.Empty;
        AddOnGroups.Clear();
        foreach (var g in groups)
        {
            AddOnGroups.Add(new AddOnGroupRow(g));
        }

        Panel = TillPanel.AddOns;
    }

    [RelayCommand]
    private void ToggleAddOn(AddOnChoiceRow? row)
    {
        if (row is null || !row.IsEnabled)
        {
            return;
        }

        var group = AddOnGroups.FirstOrDefault(g => g.Choices.Contains(row));
        if (group is null)
        {
            return;
        }

        if (row.IsSelected)
        {
            row.IsSelected = false;
            return;
        }

        if (group.Group.MaxChoices == 1)
        {
            foreach (var c in group.Choices)
            {
                c.IsSelected = false;
            }
        }
        else if (group.Choices.Count(c => c.IsSelected) >= group.Group.MaxChoices)
        {
            ErrorMessage = $"{group.Group.Name}: pick at most {group.Group.MaxChoices}.";
            return;
        }

        ErrorMessage = null;
        row.IsSelected = true;
    }

    /// <summary>Adds the dish with its chosen add-ons (each its own line under the dish) and the notes.</summary>
    [RelayCommand]
    private async Task ConfirmAddOnsAsync()
    {
        if (_addOnTile is not { } tile)
        {
            return;
        }

        foreach (var g in AddOnGroups)
        {
            var picked = g.Choices.Count(c => c.IsSelected);
            if (picked < g.Group.MinChoices)
            {
                ErrorMessage = $"{g.Group.Name}: pick at least {g.Group.MinChoices}.";
                return;
            }
        }

        var notes = AddOnGroups.SelectMany(g => g.Choices).Where(c => c.IsSelected && c.Choice.ProductId is null).Select(c => c.Choice.Name).ToList();
        if (!string.IsNullOrWhiteSpace(AddOnNote))
        {
            notes.Add(AddOnNote.Trim());
        }

        var note = notes.Count == 0 ? null : string.Join(", ", notes);
        if (note is { Length: > SaleLine.NoteMaxLength })
        {
            ErrorMessage = $"The note is at most {SaleLine.NoteMaxLength} letters.";
            return;
        }

        var picks = AddOnGroups
            .SelectMany(g => g.Choices.Where(c => c.IsSelected && c.Choice.ProductId is not null).Select(c => (Group: g.Group.Id, c.Choice)))
            .ToList();
        await ChangeAsync(lines =>
        {
            var parent = lines.Count;
            lines.Add(new CartLineInput(tile.ProductId, tile.UnitId, 1, Note: note));
            foreach (var (group, choice) in picks)
            {
                lines.Add(new CartLineInput(choice.ProductId!.Value, choice.UnitId!.Value, 1, AddOnOf: parent, AddOnGroupId: group));
            }

            EnsureContainer(lines);
            return parent;
        });
        if (ErrorMessage is null)
        {
            _addOnTile = null;
            AddOnGroups.Clear();
            Panel = TillPanel.Tiles;
        }
    }

    [RelayCommand]
    private void CancelAddOns()
    {
        _addOnTile = null;
        AddOnGroups.Clear();
        ErrorMessage = null;
        Panel = TillPanel.Tiles;
    }

    // ---- Cart line helpers ----
    private static bool HasAddOnsAt(List<CartLineInput> lines, int index) => lines.Any(l => l.AddOnOf == index);

    /// <summary>Removes a line and, for a dish, its add-ons; keeps the other add-ons pointing at their dish.</summary>
    private void RemoveLine(List<CartLineInput> lines, int index)
    {
        if (_food.ContainerProductId is { } container && lines[index].ProductId == container)
        {
            _containerRemoved = true;
        }

        var remove = new HashSet<int> { index };
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].AddOnOf == index)
            {
                remove.Add(i);
            }
        }

        var map = new Dictionary<int, int>();
        var kept = new List<CartLineInput>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (remove.Contains(i))
            {
                continue;
            }

            map[i] = kept.Count;
            kept.Add(lines[i]);
        }

        for (var i = 0; i < kept.Count; i++)
        {
            if (kept[i].AddOnOf is { } p)
            {
                kept[i] = kept[i] with { AddOnOf = map[p] };
            }
        }

        lines.Clear();
        lines.AddRange(kept);
    }

    /// <summary>When a dish's quantity changes, its add-ons follow (2 orders of adobo → 2 rice), if they were a whole multiple.</summary>
    private static void ScaleAddOns(List<CartLineInput> lines, int index, decimal newQuantity)
    {
        var old = lines[index].Quantity;
        if (old <= 0 || old == newQuantity)
        {
            return;
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].AddOnOf == index && lines[i].Quantity % old == 0)
            {
                lines[i] = lines[i] with { Quantity = lines[i].Quantity / old * newQuantity };
            }
        }
    }

    /// <summary>Take-out: adds the container charge once when the cart has a dish (unless the cashier removed it).</summary>
    private void EnsureContainer(List<CartLineInput> lines)
    {
        if (!FoodEnabled || CurrentOrderType is not (OrderType.TakeOut or OrderType.Delivery) || _containerRemoved || _food.ContainerProductId is not { } container
            || lines.Any(l => l.ProductId == container) || _containerUnitId is not { } unitId || lines.Count == 0)
        {
            return;
        }

        lines.Add(new CartLineInput(container, unitId, 1));
    }

    private Guid? _containerUnitId;

    private async Task LoadContainerUnitAsync()
    {
        _containerUnitId = null;
        if (_food.ContainerProductId is not { } container)
        {
            return;
        }

        var (hit, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<FoodHandler>().ProductsAsync([container]));
        if (hit is { Count: > 0 })
        {
            var (unit, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<TillService>().ScanAsync(hit[0].Sku));
            _containerUnitId = unit?.UnitId;
        }
    }
}
