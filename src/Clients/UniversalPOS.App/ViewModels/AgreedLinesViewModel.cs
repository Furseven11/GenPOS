using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>One item on a quotation, package, reservation or repair, with its quantity and agreed price.</summary>
/// <param name="agreed">The price agreed earlier; null = the store's price today, looked up again when saved.</param>
public sealed partial class AgreedRow(Guid productId, Guid unitId, string name, string detail, string? slot, decimal? agreed, decimal? shown)
    : ObservableObject
{
    private readonly string _priceText = shown is { } p ? Numbers.Money(p) : string.Empty;

    public Guid ProductId { get; } = productId;

    public Guid UnitId { get; } = unitId;

    public string Name { get; } = name;

    public string Detail { get; } = detail;

    public string? Slot { get; } = slot;

    public string Title => Slot is null ? Name : $"{Slot}: {Name}";

    public SerialBox Serials { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalText))]
    public partial string QuantityText { get; set; } = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalText))]
    public partial string PriceText { get; set; } = shown is { } p ? Numbers.Money(p) : string.Empty;

    public decimal? Quantity => Numbers.TryParse(QuantityText, out var q) && q > 0 ? q : null;

    public decimal? ShownPrice => Numbers.TryParse(PriceText, out var p) && p >= 0 ? p : null;

    public decimal Total => (Quantity ?? 0) * (ShownPrice ?? 0);

    public string TotalText => Numbers.Money(Total);

    /// <summary>The price to save: null when the store's price was left as it is.</summary>
    public decimal? PriceInput => PriceText.Trim() == _priceText ? agreed : ShownPrice;

    public bool HasPrice => PriceText.Trim() == _priceText ? agreed is not null || shown is not null : ShownPrice is not null;
}

/// <summary>Screens that build a list of items with agreed prices: quotations, reservations and repairs (docs/SPRINT-14.md §3, §4, §6).</summary>
public abstract partial class AgreedLinesViewModel(CommandRunner runner, INavigator navigator) : StockPickerViewModel(runner)
{
    protected INavigator Navigator { get; } = navigator;

    // ---- Customer ----------------------------------------------------------------------------------------------------

    /// <summary>A listed customer; null when the name is only typed.</summary>
    protected Guid? CustomerId { get; set; }

    [ObservableProperty]
    public partial string CustomerName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Phone { get; set; } = string.Empty;

    partial void OnCustomerNameChanged(string value) => CustomerId = null;

    protected void ShowCustomer(Guid? id, string? name, string? phone)
    {
        CustomerName = name ?? string.Empty;
        Phone = phone ?? string.Empty;
        CustomerId = id;
    }

    /// <summary>Picks a listed customer by the typed name.</summary>
    [RelayCommand]
    private async Task ChooseCustomerAsync()
    {
        var text = CustomerName;
        var found = await RunAsync((sp, _) => sp.GetRequiredService<CustomerHandler>().SearchAsync(string.IsNullOrWhiteSpace(text) ? null : text, 30));
        if (found is null)
        {
            return;
        }

        if (found.Count == 0)
        {
            ErrorMessage = "No listed customer matches. The typed name is fine too.";
            return;
        }

        var names = found.Select(c => c.Phone is null ? $"{c.Name} ({c.Code})" : $"{c.Name} ({c.Code}) · {c.Phone}").ToList();
        if (await Navigator.ChooseAsync("Customer", names) is { } chosen)
        {
            var c = found[names.IndexOf(chosen)];
            ShowCustomer(c.Id, c.Name, c.Phone ?? Phone);
        }
    }

    // ---- Items -------------------------------------------------------------------------------------------------------

    public StockProductPicker Picker { get; } = new();

    public ObservableCollection<AgreedRow> Rows { get; } = [];

    /// <summary>Parts of a PC build ("Processor"); empty hides the choice.</summary>
    public ObservableCollection<string> Slots { get; } = [];

    public bool HasSlots => Slots.Count > 0;

    [ObservableProperty]
    public partial string? SelectedSlot { get; set; }

    [ObservableProperty]
    public partial string TotalText { get; set; } = Numbers.Money(0);

    /// <summary>Name of the one-tap service item ("Add PC assembly"); null hides the button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasService))]
    public partial string? ServiceText { get; set; }

    public bool HasService => ServiceText is not null;

    public bool HasRows => Rows.Count > 0;

    protected override bool StockOnly => false;

    /// <summary>True where the units themselves are chosen now (set aside, or used in a repair).</summary>
    protected virtual bool TakesSerials => false;

    /// <summary>The service item behind <see cref="ServiceText"/>.</summary>
    protected virtual Task<ServiceItem> ServiceAsync(GadgetSettingsHandler settings) => settings.AssemblyAsync();

    [RelayCommand]
    private Task FindProductAsync() => FindAsync(Picker);

    [RelayCommand]
    private Task ChooseResultAsync(ListRow row) => ChooseAsync(Picker, row);

    protected override void OnChosen(StockProductPicker picker)
    {
        ArgumentNullException.ThrowIfNull(picker);
        if (picker.Product is not { } product)
        {
            return;
        }

        // One piece; the quantity is typed on the row.
        var unit = product.Units.FirstOrDefault(u => u.IsBase) ?? product.Units[0];
        picker.Clear();
        _ = AddAsync(product, unit);
    }

    private async Task AddAsync(ProductDetails product, ProductUnitDetails unit)
    {
        var tracked = TakesSerials && product.SerialTracking != SerialTracking.None;
        if (Rows.FirstOrDefault(r => r.ProductId == product.Id && r.UnitId == unit.UnitId && r.Slot == SelectedSlot) is { } same && !tracked)
        {
            same.QuantityText = Numbers.Quantity((same.Quantity ?? 0) + 1);
            return;
        }

        var row = new AgreedRow(product.Id, unit.UnitId, product.Name, $"{product.Sku} · {unit.UnitCode}", SelectedSlot, null, unit.Price);
        Put(row);
        if (tracked)
        {
            await OpenSerialsAsync(row, product.SerialTracking, null);
        }
    }

    private async Task OpenSerialsAsync(AgreedRow row, SerialTracking kind, IReadOnlyList<string>? serials)
    {
        var (choices, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().InStockAsync(row.ProductId));
        row.Serials.Open(kind, serials, [.. serials ?? [], .. choices ?? []]);
        row.Serials.Changed += (_, _) =>
        {
            if (row.Serials.Items.Count > (row.Quantity ?? 0))
            {
                row.QuantityText = Numbers.Quantity(row.Serials.Items.Count);
            }
        };
    }

    [RelayCommand]
    private async Task AddServiceAsync()
    {
        var item = await RunAsync(async (sp, _) =>
        {
            var service = await ServiceAsync(sp.GetRequiredService<GadgetSettingsHandler>());
            return await sp.GetRequiredService<ProductLookup>().GetDetailsAsync(service.ProductId);
        });
        if (item is not null && Rows.All(r => r.ProductId != item.Id))
        {
            var unit = item.Units.First(u => u.IsBase);
            Put(new AgreedRow(item.Id, unit.UnitId, item.Name, "Service · type the price", null, null, unit.Price));
        }
    }

    [RelayCommand]
    private void RemoveRow(AgreedRow row)
    {
        Rows.Remove(row);
        UpdateTotal();
    }

    /// <param name="keepPrices">False when the quoted prices no longer hold: stock items then take today's price.</param>
    protected async Task ShowLinesAsync(IReadOnlyList<AgreedLine> lines, bool keepPrices = true)
    {
        ArgumentNullException.ThrowIfNull(lines);
        Rows.Clear();
        var ids = lines.Where(l => l.TracksStock).Select(l => l.ProductId).Distinct().ToList();
        var (products, _) = ids.Count == 0 ? (null, null) : await Runner.RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();
            var list = new List<ProductDetails>();
            foreach (var id in ids)
            {
                if (await lookup.GetDetailsAsync(id) is { } p)
                {
                    list.Add(p);
                }
            }

            return list;
        });
        foreach (var l in lines)
        {
            var product = products?.FirstOrDefault(p => p.Id == l.ProductId);
            var today = product?.Units.FirstOrDefault(u => u.UnitId == l.UnitId)?.Price;
            var keep = keepPrices || !l.TracksStock || today is null;
            var row = new AgreedRow(l.ProductId, l.UnitId, l.Name, $"{l.Sku} · {l.UnitCode}", l.Slot, keep ? l.Price : null, keep ? l.Price : today)
            {
                QuantityText = Numbers.Quantity(l.Quantity),
            };
            Put(row);
            if (TakesSerials && product is { SerialTracking: not SerialTracking.None })
            {
                await OpenSerialsAsync(row, product.SerialTracking, l.Serials);
            }
        }

        UpdateTotal();
    }

    private void Put(AgreedRow row)
    {
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AgreedRow.TotalText))
            {
                UpdateTotal();
            }
        };
        Rows.Add(row);
        UpdateTotal();
    }

    private void UpdateTotal()
    {
        TotalText = Numbers.Money(Rows.Sum(r => r.Total));
        OnPropertyChanged(nameof(HasRows));
    }

    protected decimal RowsTotal => Rows.Sum(r => r.Total);

    protected void ShowSlots(IEnumerable<string> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        Slots.Clear();
        foreach (var s in slots)
        {
            Slots.Add(s);
        }

        OnPropertyChanged(nameof(HasSlots));
    }

    /// <summary>The typed items, or null after showing which one needs a look.</summary>
    protected List<AgreedLineInput>? ReadLines(bool allowNone = false)
    {
        ErrorMessage = null;
        if (Rows.Count == 0 && !allowNone)
        {
            ErrorMessage = "Add at least one item.";
            return null;
        }

        var list = new List<AgreedLineInput>();
        foreach (var row in Rows)
        {
            if (row.Quantity is not { } quantity)
            {
                ErrorMessage = $"{row.Name}: type a quantity more than zero.";
                return null;
            }

            if (!row.HasPrice)
            {
                ErrorMessage = $"{row.Name}: type the price.";
                return null;
            }

            list.Add(new AgreedLineInput(row.ProductId, row.UnitId, quantity, row.PriceInput, row.Slot, row.Serials.Items.Count == 0 ? null : row.Serials.Texts));
        }

        return list;
    }

    /// <summary>A date typed or picked as yyyy-MM-dd; null when empty.</summary>
    protected static DateOnly? Day(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    protected static string Text(DateOnly? day) => day?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
}
