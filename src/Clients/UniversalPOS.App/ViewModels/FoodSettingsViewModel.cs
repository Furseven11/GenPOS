using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>One choice of an add-on group being edited.</summary>
public sealed partial class AddOnChoiceEditor : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>SKU, barcode or exact name of the product the choice sells; empty = a free note ("Spicy").</summary>
    [ObservableProperty]
    public partial string ProductText { get; set; } = string.Empty;

    /// <summary>Empty = the product's own price; 0 = included (set meals); more = that price.</summary>
    [ObservableProperty]
    public partial string PriceText { get; set; } = string.Empty;
}

/// <summary>One add-on group being edited.</summary>
public sealed partial class AddOnGroupEditor : ObservableObject
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MinText { get; set; } = "0";

    [ObservableProperty]
    public partial string MaxText { get; set; } = "1";

    /// <summary>Menu items it is offered with: SKUs or exact names, separated by commas.</summary>
    [ObservableProperty]
    public partial string ItemsText { get; set; } = string.Empty;

    public ObservableCollection<AddOnChoiceEditor> Choices { get; } = [];

    public ObservableCollection<SelectableItem> Categories { get; } = [];
}

/// <summary>A kitchen station being edited: name, the categories it cooks, and this device's printer for it.</summary>
public sealed partial class StationEditor : ObservableObject
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    /// <summary>Empty = the receipt printer; or a LAN printer address, e.g. 192.168.1.60 (device setting).</summary>
    [ObservableProperty]
    public partial string PrinterText { get; set; } = string.Empty;

    public ObservableCollection<SelectableItem> Categories { get; } = [];
}

/// <summary>One item with its own price on a delivery channel.</summary>
public sealed partial class ChannelPriceEditor : ObservableObject
{
    /// <summary>SKU, barcode or exact name of the menu item.</summary>
    [ObservableProperty]
    public partial string ProductText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PriceText { get; set; } = string.Empty;
}

/// <summary>A delivery channel being edited (Sprint 08e Step 4): GrabFood, foodpanda, own rider, Facebook orders.</summary>
public sealed partial class ChannelEditor : ObservableObject
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CommissionText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MarkupText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RoundToText { get; set; } = string.Empty;

    /// <summary>Name of the payment method the till picks, or <see cref="FoodSettingsViewModel.AskMethod"/>.</summary>
    [ObservableProperty]
    public partial string? SelectedMethod { get; set; } = FoodSettingsViewModel.AskMethod;

    [ObservableProperty]
    public partial bool Active { get; set; } = true;

    public ObservableCollection<ChannelPriceEditor> Prices { get; } = [];
}

/// <summary>
/// Food service settings (Sprint 08e): turns on the carinderia/restaurant screens, sets the default order type, the
/// take-out container charge and the add-on groups (rice, sauces, set-meal choices).
/// </summary>
public sealed partial class FoodSettingsViewModel(CommandRunner runner, INavigator navigator, Hardware.IKitchenPrinterStore kitchenPrinters)
    : PageViewModel(runner)
{
    public ObservableCollection<StationEditor> Stations { get; } = [];

    // ---- Delivery channels (Sprint 08e Step 4) ----
    public const string AskMethod = "Ask at payment";

    public ObservableCollection<ChannelEditor> Channels { get; } = [];

    /// <summary>Payment method names for the channel picker, "Ask at payment" first.</summary>
    public ObservableCollection<string> MethodNames { get; } = [AskMethod];

    private IReadOnlyList<PaymentMethodSetting> _methods = [];

    [RelayCommand]
    private void AddChannel()
    {
        var name = Channels.Count switch { 0 => "GrabFood", 1 => "foodpanda", _ => string.Empty };
        Channels.Add(new ChannelEditor { Name = name });
    }

    [RelayCommand]
    private async Task RemoveChannelAsync(ChannelEditor? channel)
    {
        if (channel is not null && await navigator.ConfirmAsync("Delivery channels",
                $"Remove \"{channel.Name}\"? Past sales keep its name. To stop using it for now, switch it off instead. Save to keep the change."))
        {
            Channels.Remove(channel);
        }
    }

    [RelayCommand]
    private void AddChannelPrice(ChannelEditor? channel) => channel?.Prices.Add(new ChannelPriceEditor());

    [RelayCommand]
    private void RemoveChannelPrice(ChannelPriceEditor? price)
    {
        foreach (var c in Channels)
        {
            if (price is not null && c.Prices.Remove(price))
            {
                return;
            }
        }
    }

    /// <summary>Open orders print kitchen tickets ("Send to kitchen").</summary>
    [ObservableProperty]
    public partial bool KitchenTickets { get; set; }

    // ---- Bill-out (Sprint 08e Step 3) ----
    public static readonly IReadOnlyList<string> GroupSplitNames = ["Share by number of diners (pro-rata)", "Tick what each one ate"];

    public IReadOnlyList<string> GroupSplits => GroupSplitNames;

    /// <summary>Service charge percent; empty or 0 = off.</summary>
    [ObservableProperty]
    public partial string ServiceChargeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ServiceChargeDineIn { get; set; } = true;

    [ObservableProperty]
    public partial bool ServiceChargeTakeOut { get; set; }

    [ObservableProperty]
    public partial bool ServiceChargeDelivery { get; set; }

    /// <summary>Work the service charge out after the SC/PWD discount (default: before).</summary>
    [ObservableProperty]
    public partial bool ServiceChargeAfterSpecial { get; set; }

    [ObservableProperty]
    public partial bool Tips { get; set; }

    [ObservableProperty]
    public partial string TakeOutItemsText { get; set; } = "3";

    [ObservableProperty]
    public partial string? SelectedGroupSplit { get; set; } = GroupSplitNames[0];

    /// <summary>With no stations: this device's printer for the single "Kitchen" ticket.</summary>
    [ObservableProperty]
    public partial string DefaultPrinterText { get; set; } = string.Empty;

    [RelayCommand]
    private void AddStation()
    {
        var editor = new StationEditor { Name = Stations.Count == 0 ? "Kitchen" : Stations.Count == 1 ? "Drinks" : string.Empty };
        FillStationCategories(editor, []);
        Stations.Add(editor);
    }

    [RelayCommand]
    private async Task RemoveStationAsync(StationEditor? station)
    {
        if (station is not null && await navigator.ConfirmAsync("Kitchen stations", $"Remove the station \"{station.Name}\"? Save to keep the change."))
        {
            Stations.Remove(station);
        }
    }

    private void FillStationCategories(StationEditor editor, IReadOnlyCollection<Guid> selected)
    {
        editor.Categories.Clear();
        foreach (var c in _categories)
        {
            editor.Categories.Add(new SelectableItem(c.Id, c.Id.ToString(), c.Name, null, selected.Contains(c.Id)));
        }
    }

    [RelayCommand]
    private Task OpenModulesAsync() => navigator.GoToAsync(Routes.StoreModules);

    private static readonly string[] OrderTypeNames = ["Dine-in", "Take-out"];

    public ObservableCollection<string> OrderTypes { get; } = new(OrderTypeNames);

    public ObservableCollection<AddOnGroupEditor> Groups { get; } = [];

    private IReadOnlyList<TillCategory> _categories = [];

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    [ObservableProperty]
    public partial string? SelectedOrderType { get; set; } = OrderTypeNames[0];

    [ObservableProperty]
    public partial string ContainerText { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var loaded = await RunAsync(async (sp, _) =>
        {
            var food = sp.GetRequiredService<FoodHandler>();
            var settings = await food.GetSettingsAsync();
            var ids = settings.AddOnGroups.SelectMany(g => g.Options).Where(o => o.ProductId is not null).Select(o => o.ProductId!.Value)
                .Concat(settings.AddOnGroups.SelectMany(g => g.ProductIds))
                .Concat(settings.ContainerProductId is { } c ? [c] : [])
                .Concat(settings.ChannelList.SelectMany(ch => ch.PriceList).Select(p => p.ProductId))
                .Distinct().ToList();
            var refs = (await food.ProductsAsync(ids)).ToDictionary(p => p.Id);
            var till = sp.GetRequiredService<TillService>();
            var categories = (await till.ListCategoriesAsync()).ToList();

            // The food services' own categories, and what was ticked before.
            var own = (await till.ListCategoriesAsync(TillProducts.MenuOnly)).Select(c => c.Id)
                .Concat(settings.AddOnGroups.SelectMany(g => g.CategoryIds)).Concat(settings.StationList.SelectMany(s => s.CategoryIds)).ToHashSet();
            categories.RemoveAll(c => !own.Contains(c.Id));
            var methods = await till.ListPaymentMethodsAsync();
            return (settings, refs, categories, methods);
        });
        if (loaded.settings is null)
        {
            return;
        }

        var (s, refs, cats, methods) = loaded;
        _categories = cats;
        _methods = methods.Where(m => !m.IsAccount).ToList();
        MethodNames.Clear();
        MethodNames.Add(AskMethod);
        foreach (var m in _methods)
        {
            MethodNames.Add(m.Name);
        }

        Channels.Clear();
        foreach (var ch in s.ChannelList)
        {
            var editor = new ChannelEditor
            {
                Id = ch.Id,
                Name = ch.Name,
                CommissionText = ch.CommissionPercent == 0 ? string.Empty : ch.CommissionPercent.ToString("0.##", CultureInfo.CurrentCulture),
                MarkupText = ch.MarkupPercent == 0 ? string.Empty : ch.MarkupPercent.ToString("0.##", CultureInfo.CurrentCulture),
                RoundToText = ch.RoundTo == 0 ? string.Empty : ch.RoundTo.ToString("0.##", CultureInfo.CurrentCulture),
                SelectedMethod = _methods.FirstOrDefault(m => m.Code == ch.PaymentMethodCode)?.Name ?? AskMethod,
                Active = ch.Active,
            };
            foreach (var p in ch.PriceList)
            {
                editor.Prices.Add(new ChannelPriceEditor
                {
                    ProductText = refs.TryGetValue(p.ProductId, out var r) ? r.Sku : string.Empty,
                    PriceText = p.Price.ToString("0.##", CultureInfo.CurrentCulture),
                });
            }

            Channels.Add(editor);
        }

        Enabled = s.Enabled;
        SelectedOrderType = s.DefaultOrderType == OrderType.TakeOut ? OrderTypeNames[1] : OrderTypeNames[0];
        ContainerText = s.ContainerProductId is { } container && refs.TryGetValue(container, out var cr) ? cr.Sku : string.Empty;
        Groups.Clear();
        foreach (var g in s.AddOnGroups)
        {
            var editor = new AddOnGroupEditor
            {
                Id = g.Id,
                Name = g.Name,
                MinText = g.MinChoices.ToString(CultureInfo.InvariantCulture),
                MaxText = g.MaxChoices.ToString(CultureInfo.InvariantCulture),
                ItemsText = string.Join(", ", g.ProductIds.Select(id => refs.TryGetValue(id, out var r) ? r.Sku : null).Where(x => x is not null)),
            };
            foreach (var o in g.Options)
            {
                editor.Choices.Add(new AddOnChoiceEditor
                {
                    Name = o.Name,
                    ProductText = o.ProductId is { } pid && refs.TryGetValue(pid, out var pr) ? pr.Sku : string.Empty,
                    PriceText = o.Price is { } p ? p.ToString("0.##", CultureInfo.CurrentCulture) : string.Empty,
                });
            }

            FillCategories(editor, g.CategoryIds);
            Groups.Add(editor);
        }

        KitchenTickets = s.KitchenTickets;
        ServiceChargeText = s.ServiceChargePercent == 0 ? string.Empty : s.ServiceChargePercent.ToString("0.##", CultureInfo.CurrentCulture);
        ServiceChargeDineIn = s.ServiceChargeTypes.Contains(OrderType.DineIn);
        ServiceChargeTakeOut = s.ServiceChargeTypes.Contains(OrderType.TakeOut);
        ServiceChargeDelivery = s.ServiceChargeTypes.Contains(OrderType.Delivery);
        ServiceChargeAfterSpecial = s.ServiceChargeAfterSpecial;
        Tips = s.Tips;
        TakeOutItemsText = s.TakeOutItemsPerBeneficiary.ToString(CultureInfo.CurrentCulture);
        SelectedGroupSplit = s.DefaultGroupSplit == GroupSplit.PickItems ? GroupSplitNames[1] : GroupSplitNames[0];
        DefaultPrinterText = kitchenPrinters.Get(null) ?? string.Empty;
        Stations.Clear();
        foreach (var st in s.StationList)
        {
            var editor = new StationEditor { Id = st.Id, Name = st.Name, PrinterText = kitchenPrinters.Get(st.Id) ?? string.Empty };
            FillStationCategories(editor, st.CategoryIds);
            Stations.Add(editor);
        }
    }

    private void FillCategories(AddOnGroupEditor editor, IReadOnlyCollection<Guid> selected)
    {
        editor.Categories.Clear();
        foreach (var c in _categories)
        {
            editor.Categories.Add(new SelectableItem(c.Id, c.Id.ToString(), c.Name, null, selected.Contains(c.Id)));
        }
    }

    [RelayCommand]
    private void AddGroup()
    {
        var editor = new AddOnGroupEditor { Name = Groups.Count == 0 ? "Rice" : string.Empty };
        editor.Choices.Add(new AddOnChoiceEditor());
        FillCategories(editor, []);
        Groups.Add(editor);
    }

    [RelayCommand]
    private async Task RemoveGroupAsync(AddOnGroupEditor? group)
    {
        if (group is not null && await navigator.ConfirmAsync("Add-ons", $"Remove the group \"{group.Name}\"? Save to keep the change."))
        {
            Groups.Remove(group);
        }
    }

    [RelayCommand]
    private void AddChoice(AddOnGroupEditor? group) => group?.Choices.Add(new AddOnChoiceEditor());

    [RelayCommand]
    private void RemoveChoice(AddOnChoiceEditor? choice)
    {
        foreach (var g in Groups)
        {
            if (choice is not null && g.Choices.Remove(choice))
            {
                return;
            }
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var groups = Groups.ToList();
        var enabled = Enabled;
        var orderType = SelectedOrderType == OrderTypeNames[1] ? OrderType.TakeOut : OrderType.DineIn;
        var containerText = ContainerText.Trim();
        var kitchen = KitchenTickets;
        var stationEditors = Stations.ToList();
        foreach (var address in stationEditors.Select(st => st.PrinterText).Append(DefaultPrinterText).Where(a => !string.IsNullOrWhiteSpace(a)))
        {
            if (!Hardware.PreferencesKitchenPrinterStore.TryParse(address, out _, out _))
            {
                ErrorMessage = $"\"{address}\" is not a printer address. Type the printer's IP, e.g. 192.168.1.60 or 192.168.1.60:9100, or leave it empty.";
                return;
            }
        }

        var stations = stationEditors
            .Select(st => new KitchenStation(st.Id, st.Name.Trim(), st.Categories.Where(c => c.IsSelected).Select(c => c.Id).ToList()))
            .ToList();
        decimal serviceCharge = 0;
        if (!string.IsNullOrWhiteSpace(ServiceChargeText) && !Numbers.TryParse(ServiceChargeText, out serviceCharge))
        {
            ErrorMessage = "Enter the service charge as a percent, e.g. 10, or leave it empty for none.";
            return;
        }

        if (!int.TryParse(TakeOutItemsText.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var takeOutItems))
        {
            ErrorMessage = "Take-out SC/PWD items per person is a whole number (0 = no limit).";
            return;
        }

        var serviceTypes = new List<OrderType>();
        if (ServiceChargeDineIn)
        {
            serviceTypes.Add(OrderType.DineIn);
        }

        if (ServiceChargeTakeOut)
        {
            serviceTypes.Add(OrderType.TakeOut);
        }

        if (ServiceChargeDelivery)
        {
            serviceTypes.Add(OrderType.Delivery);
        }

        if (serviceTypes.Count == 0)
        {
            serviceTypes.Add(OrderType.DineIn);
        }

        var afterSpecial = ServiceChargeAfterSpecial;
        var tips = Tips;
        var groupSplit = SelectedGroupSplit == GroupSplitNames[1] ? GroupSplit.PickItems : GroupSplit.ProRata;
        var channelEditors = Channels.ToList();
        var methods = _methods;
        if (await RunAsync(async (sp, approvalId) =>
            {
                var food = sp.GetRequiredService<FoodHandler>();
                async Task<Guid> Find(string text, string what)
                {
                    var hit = await food.FindProductAsync(text);
                    return hit?.Id ?? throw new UniversalPOS.Application.Common.ValidationException($"{what}: no product \"{text}\". Type its SKU, barcode or exact name.");
                }

                Guid? container = containerText.Length == 0 ? null : await Find(containerText, "Container charge");
                var result = new List<AddOnGroup>();
                foreach (var g in groups)
                {
                    var name = g.Name.Trim();
                    var label = name.Length == 0 ? "An add-on group" : name;
                    if (!int.TryParse(g.MinText, NumberStyles.Integer, CultureInfo.CurrentCulture, out var min)
                        || !int.TryParse(g.MaxText, NumberStyles.Integer, CultureInfo.CurrentCulture, out var max))
                    {
                        throw new UniversalPOS.Application.Common.ValidationException($"{label}: pick-at-least and pick-at-most are whole numbers.");
                    }

                    var options = new List<AddOnOption>();
                    foreach (var c in g.Choices.Where(c => c.Name.Trim().Length > 0 || c.ProductText.Trim().Length > 0))
                    {
                        Guid? productId = c.ProductText.Trim().Length == 0 ? null : await Find(c.ProductText.Trim(), label);
                        decimal? price = null;
                        if (c.PriceText.Trim().Length > 0)
                        {
                            if (!Numbers.TryParse(c.PriceText, out var p))
                            {
                                throw new UniversalPOS.Application.Common.ValidationException($"{label}: \"{c.Name}\" price must be a number (or empty).");
                            }

                            price = p;
                        }

                        options.Add(new AddOnOption(c.Name.Trim().Length > 0 ? c.Name.Trim() : c.ProductText.Trim(), productId, price));
                    }

                    var items = new List<Guid>();
                    foreach (var part in g.ItemsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        items.Add(await Find(part, label));
                    }

                    result.Add(new AddOnGroup(g.Id, name, min, max, options, items, g.Categories.Where(x => x.IsSelected).Select(x => x.Id).ToList()));
                }

                var channels = new List<DeliveryChannel>();
                foreach (var c in channelEditors)
                {
                    var name = c.Name.Trim();
                    var label = name.Length == 0 ? "A delivery channel" : name;
                    decimal Percent(string text, string what)
                    {
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            return 0;
                        }

                        return Numbers.TryParse(text, out var v) ? v
                            : throw new UniversalPOS.Application.Common.ValidationException($"{label}: {what} must be a number (or empty for 0).");
                    }

                    var prices = new List<ChannelPrice>();
                    foreach (var p in c.Prices.Where(p => p.ProductText.Trim().Length > 0 || p.PriceText.Trim().Length > 0))
                    {
                        var item = await Find(p.ProductText.Trim(), label);
                        if (!Numbers.TryParse(p.PriceText, out var price))
                        {
                            throw new UniversalPOS.Application.Common.ValidationException($"{label}: type the price of \"{p.ProductText.Trim()}\".");
                        }

                        prices.Add(new ChannelPrice(item, price));
                    }

                    channels.Add(new DeliveryChannel(c.Id, name, Percent(c.CommissionText, "the commission"), Percent(c.MarkupText, "the markup"),
                        Percent(c.RoundToText, "round to"), methods.FirstOrDefault(m => m.Name == c.SelectedMethod)?.Code, prices, c.Active));
                }

                await food.SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(enabled, orderType, container, result, kitchen, stations,
                    serviceCharge, serviceTypes, afterSpecial, null, tips, takeOutItems, groupSplit, channels), approvalId));
            }))
        {
            kitchenPrinters.Set(null, DefaultPrinterText);
            foreach (var st in stationEditors)
            {
                kitchenPrinters.Set(st.Id, st.PrinterText);
            }

            Notify.Show(NoticeKind.Success, "Saved.");
            if (AppChrome.Current is { } chrome)
            {
                await chrome.RefreshModulesAsync();
            }
        }
    }
}
