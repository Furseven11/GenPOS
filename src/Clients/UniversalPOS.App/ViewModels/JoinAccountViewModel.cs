using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Devices;

namespace UniversalPOS.App.ViewModels;

/// <summary>First run, "Link to account": a new device joins an existing business with a one-time code.</summary>
public sealed partial class JoinAccountViewModel(CommandRunner runner, INavigator navigator, IAppEnvironment environment)
    : PageViewModel(runner)
{
    [ObservableProperty]
    public partial string ActivationCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DeviceName { get; set; } = environment.DeviceName;

    [RelayCommand]
    private async Task JoinAsync()
    {
        var ok = await RunAsync((sp, _) => sp.GetRequiredService<DeviceCloudLinkHandler>().JoinAccountAsync(
            new JoinAccountCommand(ActivationCode, DeviceName, environment.Platform, environment.AppVersion)));
        if (ok)
        {
            ActivationCode = string.Empty;
            await navigator.GoToAsync(Routes.FirstUser);
        }
    }

    [RelayCommand]
    private Task CancelAsync() => navigator.BackAsync();
}
