using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>"Expiration dates" on the page of one item (docs/SPRINT-51.md).</summary>
public sealed partial class StockItemViewModel
{
    private const string TakeOutChoice = "Take out of stock";
    private const string RemoveChoice = "Wrong date, remove it";

    public ObservableCollection<ExpiringRow> Dates { get; } = [];

    /// <summary>Goods with serial numbers don't expire.</summary>
    [ObservableProperty]
    public partial bool ShowDates { get; set; }

    /// <summary>"5 PC", in stock without a date; blank when all have one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUndated))]
    public partial string UndatedText { get; set; } = string.Empty;

    public bool HasUndated => UndatedText.Length > 0;

    [ObservableProperty]
    public partial bool IsAddingDate { get; set; }

    [ObservableProperty]
    public partial string DateQuantity { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DateValue { get; set; } = string.Empty;

    private async Task LoadDatesAsync()
    {
        ShowDates = Area != BusinessArea.Gadgets;
        if (!ShowDates)
        {
            return;
        }

        var (id, area) = (_productId, Area);
        var found = await RunAsync(async (sp, _) =>
        {
            var expiry = sp.GetRequiredService<ExpiryHandler>();
            return new DatesOfItem(await expiry.OfItemAsync(id, area), await expiry.WarnDaysAsync());
        });
        if (found is null)
        {
            return;
        }

        Dates.Clear();
        foreach (var row in found.Dates.Rows)
        {
            Dates.Add(ExpiryText.OfItem(row, found.WarnDays, CanAdjust));
        }

        UndatedText = found.Dates.Undated > 0 ? $"{Numbers.Quantity(found.Dates.Undated)} {found.Dates.UnitCode}" : string.Empty;
    }

    [RelayCommand]
    private void OpenAddDate()
    {
        IsAddingDate = !IsAddingDate;
        DateValue = string.Empty;
        DateQuantity = IsAddingDate ? UndatedText.Split(' ')[0] : string.Empty;
    }

    [RelayCommand]
    private async Task SaveDateAsync()
    {
        if (!Numbers.TryParse(DateQuantity, out var quantity) || quantity <= 0)
        {
            ErrorMessage = $"Type how many {BaseUnitCode} have this date.";
            return;
        }

        if (ExpiryText.Read(DateValue) is not { } date)
        {
            ErrorMessage = "Choose the expiration date on the pack.";
            return;
        }

        var (id, area) = (_productId, Area);
        if (await RunAsync((sp, approvalId) => Add(sp, new AddExpiryCommand(id, quantity, date, approvalId, area))))
        {
            IsAddingDate = false;
            await LoadDatesAsync();
            Notify.Show(NoticeKind.Success, $"{Numbers.Quantity(quantity)} {BaseUnitCode}, {ExpiryText.Date(date)}.", "Date saved");
        }
    }

    [RelayCommand]
    private async Task ChangeDateAsync(ExpiringRow row)
    {
        ErrorMessage = null;
        var choice = await navigator.ChooseAsync($"{row.Title}, {row.Detail}", [TakeOutChoice, RemoveChoice]);
        if (choice == RemoveChoice)
        {
            if (await RunAsync((sp, approvalId) => Remove(sp, new RemoveExpiryCommand(row.Id, approvalId))))
            {
                await LoadDatesAsync();
                Notify.Show(NoticeKind.Success, "Date removed. The stock did not change.");
            }

            return;
        }

        if (choice is null || await ExpiryText.AskFoundAsync(navigator, row.Row) is not { } answer)
        {
            return;
        }

        if (answer.Error is { } wrong)
        {
            ErrorMessage = wrong;
            return;
        }

        if (await RunAsync((sp, approvalId) => StockViewModel.TakeOut(sp, new TakeOutExpiryCommand(row.Id, answer.Found, approvalId))))
        {
            await RefreshAsync();
            Notify.Show(NoticeKind.Success, ExpiryText.TakenOut(row.Row, answer.Found));
        }
    }

    private static Task Add(IServiceProvider sp, AddExpiryCommand command) => sp.GetRequiredService<ExpiryHandler>().AddAsync(command);

    private static Task Remove(IServiceProvider sp, RemoveExpiryCommand command) => sp.GetRequiredService<ExpiryHandler>().RemoveAsync(command);

    private sealed record DatesOfItem(ItemExpiries Dates, int WarnDays);
}
