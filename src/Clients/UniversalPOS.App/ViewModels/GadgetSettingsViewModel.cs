using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>Setup of the Computers and gadgets module (docs/SPRINT-14.md §8): lists are typed one per line.</summary>
public sealed partial class GadgetSettingsViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    [ObservableProperty]
    public partial string Lenders { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Slots { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string QuotationDays { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReservationDays { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DepositRule { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool AskSalesperson { get; set; }

    public async Task LoadAsync()
    {
        if (await RunAsync((sp, _) => sp.GetRequiredService<GadgetSettingsHandler>().GetAsync()) is not { } s)
        {
            return;
        }

        Lenders = string.Join('\n', s.Lenders);
        Slots = string.Join('\n', s.Slots);
        QuotationDays = Numbers.Quantity(s.QuotationDays);
        ReservationDays = Numbers.Quantity(s.ReservationDays);
        DepositRule = s.DepositRule;
        AskSalesperson = s.AskSalesperson;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!Numbers.TryParse(QuotationDays, out var quote) || !Numbers.TryParse(ReservationDays, out var keep) || quote != Math.Floor(quote) || keep != Math.Floor(keep)
            || quote is < 1 or > 365 || keep is < 1 or > 365)
        {
            ErrorMessage = "Days are whole numbers from 1 to 365.";
            return;
        }

        var command = new SaveGadgetSettingsCommand(Split(Lenders), Split(Slots), (int)quote, (int)keep, DepositRule, AskSalesperson);
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<GadgetSettingsHandler>().SaveAsync(command with { ApprovalId = approvalId })))
        {
            Notify.Show(NoticeKind.Success, "Saved.");
            await navigator.BackAsync();
        }
    }

    private static string[] Split(string text) => text.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
