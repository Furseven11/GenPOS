using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// The business exists but has no users: a device set up with Sprint 01 (creates the Owner) or a device that
/// joined an existing account (creates a store Admin).
/// </summary>
public sealed partial class FirstUserViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    [ObservableProperty]
    public partial string Heading { get; set; } = "Create the owner account";

    [ObservableProperty]
    public partial string Explanation { get; set; } =
        "This account can do everything, including linking the business to a cloud account. Keep the password safe.";

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Username { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Pin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PinConfirm { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PasswordConfirm { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var joined = await RunAsync((sp, _) => sp.GetRequiredService<FirstUserHandler>().IsJoinedDeviceAsync());
        if (joined)
        {
            Heading = "Create the store admin account";
            Explanation = "This device joined an existing business. This account manages users and settings for this store.";
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (Pin != PinConfirm)
        {
            ErrorMessage = "The two PINs are not the same.";
            return;
        }

        if (Password != PasswordConfirm)
        {
            ErrorMessage = "The two passwords are not the same.";
            return;
        }

        var ok = await RunAsync(async (sp, _) =>
        {
            await sp.GetRequiredService<FirstUserHandler>().CreateAsync(new FirstUserInput(Username, DisplayName, Pin, Password));
        });
        if (ok)
        {
            Pin = PinConfirm = Password = PasswordConfirm = string.Empty;
            await navigator.GoToAsync(Routes.SignIn);
        }
    }
}
