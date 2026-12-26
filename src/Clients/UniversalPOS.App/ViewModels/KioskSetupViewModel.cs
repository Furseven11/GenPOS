using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Application.Identity;
using UniversalPOS.Infrastructure.SelfOrdering;

namespace UniversalPOS.App.ViewModels;

/// <summary>Turns this device into a kiosk of a till in the same network (docs/SPRINT-19.md §4).</summary>
public sealed partial class KioskSetupViewModel(CommandRunner runner, INavigator navigator, KioskTillClient till, ICurrentSession session) : PageViewModel(runner)
{
    [ObservableProperty]
    public partial string TillAddress { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string KioskName { get; set; } = "Kiosk";

    [ObservableProperty]
    public partial string ExitPin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ExitPinConfirm { get; set; } = string.Empty;

    /// <summary>This device already has a store, whose data stays.</summary>
    public bool HasStore => session.Current is not null;

    [RelayCommand]
    private async Task StartAsync()
    {
        if (ExitPin != ExitPinConfirm)
        {
            ErrorMessage = "The two PINs are not the same.";
            return;
        }

        var address = TillAddress.Trim();
        var done = await RunAsync(async (sp, _) =>
        {
            var setup = sp.GetRequiredService<KioskSetupHandler>();
            await setup.CheckAsync(ExitPin); // before the code is used up
            var paired = await till.PairAsync(address, Code.Replace(" ", string.Empty, StringComparison.Ordinal), KioskName);
            await setup.SaveAsync(address, paired.Key, KioskName.Trim(), paired.StoreName, ExitPin);
            if (session.Current is not null)
            {
                await sp.GetRequiredService<SignInHandler>().SignOutAsync(); // customers must never reach a signed-in store
            }
        });
        if (done)
        {
            Code = ExitPin = ExitPinConfirm = string.Empty;
            await navigator.GoToAsync(Routes.Kiosk);
        }
    }

    [RelayCommand]
    private Task CancelAsync() => navigator.BackAsync();
}
