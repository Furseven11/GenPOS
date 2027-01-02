using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>One item's stock at this store: on hand, cost (if allowed), reorder level and movement history.</summary>
public sealed partial class StockItemViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    private Guid _productId;

    /// <summary>The service the item was opened in: its stock, low-stock level and history. Null = the whole branch.</summary>
    public BusinessArea? Area { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOthers))]
    public partial string OthersLine { get; set; } = string.Empty;

    public bool HasOthers => OthersLine.Length > 0;

    public ObservableCollection<ListRow> History { get; } = [];

    [ObservableProperty]
    public partial string Heading { get; set; } = "Stock item";

    [ObservableProperty]
    public partial string OnHandLine { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CostLine { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCost { get; set; }

    [ObservableProperty]
    public partial string ReorderLevel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BaseUnitCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanAdjust { get; set; }

    [ObservableProperty]
    public partial ListRow? SelectedMovement { get; set; }

    public async Task LoadAsync(Guid productId)
    {
        _productId = productId;
        CanAdjust = session.Current?.Has(Permissions.InventoryAdjust) == true;
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var d = await RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().GetProductStockAsync(_productId, area: Area));
        if (d is null)
        {
            return;
        }

        var several = AppChrome.Current?.Businesses.Count > 1;
        Heading = several && d.Service is { } service ? $"{d.Name} in {BusinessAreas.Title(service)}" : d.Name;
        OthersLine = d.OtherServices is { } others ? $"In other services: {others}" : string.Empty;
        BaseUnitCode = d.BaseUnitCode;
        var status = d.Status switch
        {
            StockStatus.Out => "Out of stock",
            StockStatus.Low => "Low stock",
            _ => "In stock",
        };
        OnHandLine = $"{d.Sku} · {status}: {d.OnHandText}";
        HasCost = d.AverageCost is not null;
        CostLine = HasCost ? $"Average cost {Numbers.Money(d.AverageCost)} per {d.BaseUnitCode} · stock value {Numbers.Money(d.Value)}" : string.Empty;
        ReorderLevel = d.ReorderLevel == 0 ? string.Empty : Numbers.Quantity(d.ReorderLevel);

        History.Clear();
        _transferIds.Clear();
        foreach (var m in d.Movements)
        {
            var sign = m.QuantityDelta > 0 ? "+" : string.Empty;
            var what = (m.MovedText ?? InventoryText.MovementTitle(m.Type)) + (m.IsReversal ? " (reversal)" : string.Empty)
                       + (m.Reason is { } reason ? $" · {reason}" : string.Empty);
            var cost = m.UnitCost is { } c ? $" · cost {Numbers.Money(c)}" : string.Empty;
            var detail = string.Join(" · ", new[]
                {
                    m.OccurredAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                    $"{sign}{Numbers.Quantity(m.QuantityDelta)} {d.BaseUnitCode} (entered {m.Entered})",
                    several && d.Service is null ? m.Service : null,
                    m.DocumentNumber,
                    m.UserName,
                    m.OtherTill ? "other counter" : null,
                }.Where(x => !string.IsNullOrEmpty(x))) + cost;
            if (m.DocumentId is { } transferId
                && m.MovedText is null && m.Type is StockMovementType.TransferOut or StockMovementType.TransferIn or StockMovementType.TransferBack)
            {
                _transferIds.Add(transferId);
            }

            History.Add(new ListRow(m.DocumentId ?? Guid.Empty, what, detail));
        }

        await LoadDatesAsync();
    }

    [RelayCommand]
    private async Task SaveReorderLevelAsync()
    {
        var text = ReorderLevel.Trim();
        decimal level = 0m;
        if (text.Length > 0 && !Numbers.TryParse(text, out level))
        {
            ErrorMessage = "Type the reorder level as a number, e.g. 10.";
            return;
        }

        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<InventoryHandler>().SetReorderLevelAsync(new SetReorderLevelCommand(_productId, level, approvalId, Area))))
        {
            await RefreshAsync();
            Notify.Show(NoticeKind.Success, "Reorder level saved.");
        }
    }

    /// <summary>Movements of a transfer open the transfer; the others open their stock document.</summary>
    private readonly HashSet<Guid> _transferIds = [];

    [RelayCommand]
    private async Task OpenMovementAsync()
    {
        if (SelectedMovement is { } row)
        {
            SelectedMovement = null;
            if (row.Id != Guid.Empty)
            {
                await navigator.GoToAsync(_transferIds.Contains(row.Id) ? Routes.Transfer : Routes.StockDocument, AreaQuery.With(Area, (Routes.IdParameter, row.Id)));
            }
        }
    }
}

/// <summary>Words for inventory types on the screens.</summary>
public static class InventoryText
{
    public static string MovementTitle(StockMovementType type) => type switch
    {
        StockMovementType.Opening => "Opening stock",
        StockMovementType.Receipt => "Delivery",
        StockMovementType.AdjustmentIn => "Adjustment in",
        StockMovementType.AdjustmentOut => "Adjustment out",
        StockMovementType.ConversionOut => "Opened / repacked (out)",
        StockMovementType.ConversionIn => "Opened / repacked (in)",
        StockMovementType.CountVariance => "Count difference",
        StockMovementType.Sale => "Sale",
        StockMovementType.Return => "Return",
        StockMovementType.Ingredient => "Used in a recipe",
        StockMovementType.TransferOut => "Sent to another branch or service",
        StockMovementType.TransferIn => "Received from another branch or service",
        StockMovementType.TransferBack => "Transfer put back",
        StockMovementType.WarrantyOut => "Given under warranty or used in a repair",
        StockMovementType.WarrantyIn => "Back from a warranty claim",
        _ => type.ToString(),
    };

    public static string ReasonTitle(AdjustmentReason reason) => reason switch
    {
        AdjustmentReason.Found => "Found",
        AdjustmentReason.Damage => "Damaged",
        AdjustmentReason.Spoilage => "Spoiled",
        AdjustmentReason.Expired => "Expired",
        AdjustmentReason.TheftOrLoss => "Theft or loss",
        AdjustmentReason.OwnUse => "Own use",
        _ => "Other",
    };
}
