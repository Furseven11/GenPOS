using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>"Expiring soon", one of the choices of the stock list (docs/SPRINT-51.md).</summary>
public sealed partial class StockViewModel
{
    private static readonly Option ExpiringOption = new(new Guid("00000000-0000-0000-0000-000000000005"), "Expiring soon");

    public ObservableCollection<ExpiringRow> Expiring { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNormalList))]
    public partial bool IsExpiringList { get; set; }

    public bool IsNormalList => !IsExpiringList;

    /// <summary>The list shows what expires within this many days.</summary>
    [ObservableProperty]
    public partial string WarnDays { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NothingExpires { get; set; } = string.Empty;

    /// <summary>Goods with serial numbers don't expire.</summary>
    private void OfferExpiring()
    {
        if (Area == BusinessArea.Gadgets || Filters.Contains(ExpiringOption))
        {
            return;
        }

        Filters.Add(ExpiringOption);
        Statuses.Add(new ChipRow(ExpiringOption.Id, ExpiringOption.Title, false));
    }

    private async Task ListExpiringAsync()
    {
        var area = Area;
        if (await RunAsync((sp, _) => sp.GetRequiredService<ExpiryHandler>().SoonAsync(area)) is not { } list)
        {
            return;
        }

        var inCategories = await Categories.ItemsAsync(Runner);
        var words = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var rows = list.Rows.Where(r => inCategories?.Contains(r.ProductId) != false)
            .Where(r => words.All(w => r.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) || r.Sku.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        Expiring.Clear();
        foreach (var row in rows)
        {
            Expiring.Add(ExpiryText.InList(row, CanAdjust));
        }

        WarnDays = list.WarnDays.ToString(System.Globalization.CultureInfo.CurrentCulture);
        NothingExpires = $"Nothing expires in the next {list.WarnDays} days. An item is listed here when its expiration date was typed on a delivery, or on the item's own page.";
        var expired = rows.Count(r => r.IsExpired);
        FilterText = Filtered(ExpiringOption.Title, [.. Categories.Choices.Where(c => c.IsSelected).Select(c => c.Title)]);
        ShowText = rows.Count == 1 ? "Show 1 item" : $"Show {rows.Count} items";
        Summary = $"{expired} expired · {rows.Count - expired} in the next {list.WarnDays} days";
    }

    [RelayCommand]
    private async Task TakeOutAsync(ExpiringRow row)
    {
        ErrorMessage = null;
        if (await ExpiryText.AskFoundAsync(navigator, row.Row) is not { } answer)
        {
            return;
        }

        if (answer.Error is { } wrong)
        {
            ErrorMessage = wrong;
            return;
        }

        if (await RunAsync((sp, approvalId) => TakeOut(sp, new TakeOutExpiryCommand(row.Id, answer.Found, approvalId))))
        {
            await SearchAsync();
            Notify.Show(NoticeKind.Success, ExpiryText.TakenOut(row.Row, answer.Found), row.Row.Name);
        }
    }

    internal static Task TakeOut(IServiceProvider sp, TakeOutExpiryCommand command) => sp.GetRequiredService<ExpiryHandler>().TakeOutAsync(command);

    [RelayCommand]
    private Task OpenExpiringAsync(ExpiringRow row) =>
        navigator.GoToAsync(Routes.StockItem, AreaQuery.With(Area ?? row.Row.Area, (Routes.IdParameter, row.Row.ProductId)));

    [RelayCommand]
    private async Task SaveWarnDaysAsync()
    {
        if (!int.TryParse(WarnDays, out var days))
        {
            ErrorMessage = "Type the number of days, e.g. 30.";
            return;
        }

        if (await RunAsync((sp, approvalId) => SetDays(sp, new SetExpiryWarningCommand(days, approvalId))))
        {
            await SearchAsync();
            Notify.Show(NoticeKind.Success, $"The list now shows what expires in {days} days.");
        }
    }

    private static Task SetDays(IServiceProvider sp, SetExpiryWarningCommand command) => sp.GetRequiredService<ExpiryHandler>().SetWarnDaysAsync(command);
}
