using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>The signed-in user changes their own PIN or password.</summary>
public sealed partial class ChangeCredentialsViewModel(CommandRunner runner) : PageViewModel(runner)
{
    [ObservableProperty]
    public partial string CurrentPin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPinConfirm { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CurrentPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewPasswordConfirm { get; set; } = string.Empty;

    [RelayCommand]
    private async Task ChangePinAsync()
    {
        if (NewPin != NewPinConfirm)
        {
            ErrorMessage = "The two new PINs are not the same.";
            return;
        }

        var command = new ChangeOwnPinCommand(CurrentPin, NewPin);
        var ok = await RunAsync((sp, _) => sp.GetRequiredService<UserManagementHandler>().ChangeOwnPinAsync(command));
        CurrentPin = NewPin = NewPinConfirm = string.Empty;
        if (ok)
        {
            Notify.Show(NoticeKind.Success, "PIN changed.");
        }
    }

    [RelayCommand]
    private async Task ChangePasswordAsync()
    {
        if (NewPassword != NewPasswordConfirm)
        {
            ErrorMessage = "The two new passwords are not the same.";
            return;
        }

        var command = new ChangeOwnPasswordCommand(CurrentPassword, NewPassword);
        var ok = await RunAsync((sp, _) => sp.GetRequiredService<UserManagementHandler>().ChangeOwnPasswordAsync(command));
        CurrentPassword = NewPassword = NewPasswordConfirm = string.Empty;
        if (ok)
        {
            Notify.Show(NoticeKind.Success, "Password changed.");
        }
    }
}
