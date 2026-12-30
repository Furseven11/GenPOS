using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.App.ViewModels;

/// <summary>One item being moved, with what each service has before and after.</summary>
/// <param name="InBase">The quantity in the unit the item is counted in.</param>
public sealed record ServiceMoveLine(Guid ProductId, Guid UnitId, decimal Quantity, decimal InBase, string Title, string QuantityText, string Before, string After);

/// <summary>
/// "Move to another service" (docs/SPRINT-39.md): goods of one service of this branch go to another, e.g. 12 Coke from the Store to
/// the Carinderia. It counts at once, at the cost they have; nothing has to be received.
/// </summary>
public sealed partial class ServiceMoveViewModel(CommandRunner runner, INavigator navigator) : StockPickerViewModel(runner)
{
    private readonly Dictionary<Guid, Counted> _stock = [];

    public StockProductPicker Picker => field ??= new(this);

    public ObservableCollection<ServiceMoveLine> Lines { get; } = [];

    /// <summary>The other services of this branch.</summary>
    public ObservableCollection<AreaChoice> Targets { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MoveText), nameof(ToTitle))]
    public partial AreaChoice? Target { get; set; }

    [ObservableProperty]
    public partial string LineQuantity { get; set; } = string.Empty;

    /// <summary>"Store has 48 PC, Carinderia has 0 PC", for the item being added.</summary>
    [ObservableProperty]
    public partial string HasText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasLines { get; set; }

    public string FromText => $"From {FromTitle} to";

    public string MoveText => Target is null ? "Choose where it goes" : $"Move to {ToTitle}";

    public string ToTitle => Target?.Title ?? string.Empty;

    private BusinessArea From => Area ?? BusinessArea.Store;

    private string FromTitle => BusinessAreas.Title(From);

    public async Task LoadAsync(Guid? productId)
    {
        if (Targets.Count > 0)
        {
            return;
        }

        foreach (var hub in (AppChrome.Current?.Businesses ?? []).Where(h => h.Area != From))
        {
            Targets.Add(new AreaChoice(hub));
        }

        OnPropertyChanged(nameof(FromText));
        Choose(Targets.FirstOrDefault());
        if (productId is { } id)
        {
            await ChooseAsync(Picker, new ListRow(id, string.Empty, string.Empty));
        }
    }

    [RelayCommand]
    private void Choose(AreaChoice? target)
    {
        if (target is null || target == Target)
        {
            return;
        }

        Target = target;
        foreach (var t in Targets)
        {
            t.IsOn = t == target;
        }

        _ = CountAgainAsync();
    }

    /// <summary>Another place to go to has other stock.</summary>
    private async Task CountAgainAsync()
    {
        _stock.Clear();
        foreach (var id in Lines.Select(l => l.ProductId).Append(Picker.Product?.Id ?? Guid.Empty).Where(i => i != Guid.Empty).Distinct().ToList())
        {
            await CountAsync(id);
        }

        ShowLines();
        ShowHas();
    }

    protected override void OnChosen(StockProductPicker picker)
    {
        LineQuantity = string.Empty;
        HasText = string.Empty;
        _ = ShowChosenAsync(picker.Product!.Id);
    }

    private async Task ShowChosenAsync(Guid id)
    {
        await CountAsync(id);
        ShowHas();
    }

    private void ShowHas()
    {
        if (Picker.Product is { } p && _stock.TryGetValue(p.Id, out var s))
        {
            HasText = $"{FromTitle} has {Numbers.Quantity(s.Here)} {s.Unit}, {ToTitle} has {Numbers.Quantity(s.There)} {s.Unit}";
        }
    }

    private async Task CountAsync(Guid id)
    {
        if (_stock.ContainsKey(id) || Target is not { Area: var to })
        {
            return;
        }

        var from = From;
        var (found, error) = await Runner.RunAsync(async (sp, _) =>
        {
            var product = await sp.GetRequiredService<ProductLookup>().GetDetailsAsync(id);
            var queries = sp.GetRequiredService<InventoryQueries>();

            // An item that a service does not use has nothing there.
            async Task<decimal> At(BusinessArea area) =>
                (product.Areas & area) == 0 ? 0 : (await queries.OnHandAsync([id], area: area)).GetValueOrDefault(id)?.OnHand ?? 0;
            return new Counted(await At(from), await At(to), product.Units.FirstOrDefault(u => u.IsBase)?.UnitCode ?? string.Empty);
        });
        if (error is not null)
        {
            ErrorMessage = error;
        }
        else if (found is not null && Target?.Area == to)
        {
            _stock[id] = found;
        }
    }

    [RelayCommand]
    private void AddLine()
    {
        ErrorMessage = null;
        if (Picker.Product is not { } product || Picker.SelectedUnit is not { } unit || Target is null)
        {
            ErrorMessage = "Scan or search for an item first.";
            return;
        }

        if (!Numbers.TryParse(LineQuantity, out var quantity) || quantity <= 0)
        {
            ErrorMessage = "Type how many you are moving.";
            return;
        }

        var size = product.Units.FirstOrDefault(u => u.UnitId == unit.Id)?.QuantityInBase ?? 1;
        var same = Lines.FirstOrDefault(l => l.ProductId == product.Id && l.UnitId == unit.Id);
        var total = Lines.Where(l => l.ProductId == product.Id).Sum(l => l.InBase) + (quantity * size);
        if (_stock.TryGetValue(product.Id, out var stock) && total > stock.Here)
        {
            ErrorMessage = $"{FromTitle} has only {Numbers.Quantity(stock.Here)} {stock.Unit} of {product.Name}.";
            return;
        }

        quantity += same?.Quantity ?? 0;
        var line = new ServiceMoveLine(product.Id, unit.Id, quantity, quantity * size, product.Name, $"{Numbers.Quantity(quantity)} {Picker.UnitCode(unit.Id)}", string.Empty, string.Empty);
        if (same is null)
        {
            Lines.Add(line);
        }
        else
        {
            Lines[Lines.IndexOf(same)] = line;
        }

        ShowLines();
        Picker.Clear();
        LineQuantity = HasText = string.Empty;
    }

    [RelayCommand]
    private void RemoveLine(ServiceMoveLine row)
    {
        Lines.Remove(row);
        ShowLines();
    }

    private void ShowLines()
    {
        HasLines = Lines.Count > 0;
        for (var i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            if (_stock.TryGetValue(line.ProductId, out var s))
            {
                var moved = Lines.Where(l => l.ProductId == line.ProductId).Sum(l => l.InBase);
                Lines[i] = line with
                {
                    Before = $"{FromTitle} has {Numbers.Quantity(s.Here)} {s.Unit}, {ToTitle} has {Numbers.Quantity(s.There)} {s.Unit}",
                    After = $"After this: {FromTitle} {Numbers.Quantity(s.Here - moved)} {s.Unit}, {ToTitle} {Numbers.Quantity(s.There + moved)} {s.Unit}",
                };
            }
        }
    }

    [RelayCommand]
    private async Task MoveAsync()
    {
        if (Picker.Product is not null && LineQuantity.Length > 0)
        {
            AddLine(); // typed but not added yet: it is meant to go along
            if (HasError)
            {
                return;
            }
        }

        if (Target is not { } target || Lines.Count == 0)
        {
            ErrorMessage = "Add at least one item.";
            return;
        }

        var command = new EditStockDocumentCommand(null, StockDocumentType.ServiceTransfer, null, null, null, Notes,
            Lines.Select(l => new StockLineInput(l.ProductId, l.UnitId, l.Quantity)).ToList(), Post: true, Area: From, ToArea: target.Area);
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<InventoryHandler>().SaveAsync(command with { ApprovalId = approvalId })) is not { } saved)
        {
            return;
        }

        Notify.Show(NoticeKind.Success, $"{(Lines.Count == 1 ? $"{Lines[0].QuantityText} of {Lines[0].Title} is" : $"{Lines.Count} items are")} now in {target.Title}. Saved as {saved.Number}.", "Moved");
        await navigator.BackAsync();
    }

    private sealed record Counted(decimal Here, decimal There, string Unit);
}
