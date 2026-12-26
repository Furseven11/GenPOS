using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Application.Identity;
using UniversalPOS.Infrastructure.SelfOrdering;

namespace UniversalPOS.App.ViewModels;

/// <summary>This device as a kiosk: the ordering page, and the staff's way out behind the exit PIN (docs/SPRINT-19.md §4).</summary>
public sealed partial class KioskViewModel(CommandRunner runner, INavigator navigator, IUiDispatcher dispatcher, KioskGateway gateway, KioskTillClient till,
    SelfOrderServer selfOrdering) : PageViewModel(runner)
{
    /// <summary>The page to show in the web view; set again to load it anew.</summary>
    [ObservableProperty]
    public partial Uri? PageAddress { get; set; }

    [ObservableProperty]
    public partial bool MenuOpen { get; set; }

    [ObservableProperty]
    public partial string Pin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TillAddress { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        gateway.ExitAsked -= OnExitAsked;
        gateway.ExitAsked += OnExitAsked;
        if (PageAddress is not null)
        {
            return;
        }

        var setup = await RunAsync((sp, _) => sp.GetRequiredService<KioskSetupHandler>().GetAsync());
        if (setup is not null)
        {
            TillAddress = setup.TillAddress;
            PageAddress = gateway.Start(setup);
        }
    }

    public void Unload() => gateway.ExitAsked -= OnExitAsked;

    private void OnExitAsked(object? sender, EventArgs e) => dispatcher.Post(() =>
    {
        Pin = string.Empty;
        ErrorMessage = null;
        MenuOpen = true;
    });

    [RelayCommand]
    private void CloseMenu()
    {
        Pin = string.Empty;
        ErrorMessage = null;
        MenuOpen = false;
    }

    [RelayCommand]
    private async Task SaveAddressAsync()
    {
        var address = TillAddress.Trim();
        var pin = Pin;
        var setup = await RunAsync(async (sp, _) =>
        {
            till.TillAddress(address); // refuses anything outside the store's network
            var handler = sp.GetRequiredService<KioskSetupHandler>();
            await handler.ChangeAddressAsync(pin, address);
            return await handler.GetAsync();
        });
        Pin = string.Empty;
        if (setup is not null)
        {
            gateway.Start(setup);
            MenuOpen = false;
        }
    }

    [RelayCommand]
    private async Task LeaveAsync()
    {
        var pin = Pin;
        var state = StartupState.NotSetUp;
        var done = await RunAsync(async (sp, _) =>
        {
            await sp.GetRequiredService<KioskSetupHandler>().LeaveAsync(pin);
            state = await sp.GetRequiredService<FirstUserHandler>().GetStartupStateAsync();
        });
        Pin = string.Empty;
        if (!done)
        {
            return;
        }

        MenuOpen = false;
        await gateway.DisposeAsync();
        PageAddress = null;
        await selfOrdering.RefreshAsync(); // the store on this device may be a till with kiosks of its own
        await navigator.GoToAsync(state switch
        {
            StartupState.NotSetUp => Routes.FirstRun,
            StartupState.NeedsFirstUser => Routes.FirstUser,
            _ => Routes.SignIn,
        });
    }
}
