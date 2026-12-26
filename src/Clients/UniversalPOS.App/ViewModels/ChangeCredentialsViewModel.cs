using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>The signed-in user changes their own PIN or password, and turns fingerprint on or off for this device.</summary>
public sealed partial class ChangeCredentialsViewModel(CommandRunner runner, ICurrentSession session) : PageViewModel(runner)
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFingerprint), nameof(IsFingerprintOn), nameof(CanTurnOnFingerprint), nameof(FingerprintText))]
    public partial FingerprintState Fingerprint { get; set; } = FingerprintState.None;

    [ObservableProperty]
    public partial string FingerprintPin { get; set; } = string.Empty;

    public bool ShowFingerprint => Fingerprint.IsSupported;

    public bool IsFingerprintOn => Fingerprint.IsOnFor(session.Current?.UserId);

    public bool CanTurnOnFingerprint => Fingerprint.Support == FingerprintSupport.Ready && !IsFingerprintOn;

    public string FingerprintText => IsFingerprintOn ? "On: your fingerprint signs you in and unlocks the screen on this device."
        : Fingerprint.Support == FingerprintSupport.NoFingerSaved ? "Save your fingerprint in the phone's own Settings first, then open this screen again."
        : Fingerprint.UserId is not null ? $"On for {Fingerprint.DisplayName}. Only one person can use fingerprint on a device, so turning it on for you turns it off for them."
        : "Off. Turn it on to sign in and unlock the screen without typing your PIN.";

    public async Task LoadAsync()
    {
        var (state, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<FingerprintHandler>().GetStateAsync());
        Fingerprint = state ?? FingerprintState.None;
    }

    [RelayCommand]
    private async Task TurnOnFingerprintAsync()
    {
        if (FingerprintPin.Length == 0)
        {
            ErrorMessage = "Enter your PIN to turn on fingerprint.";
            return;
        }

        var pin = FingerprintPin;
        FingerprintPin = string.Empty;
        if (!await Notify.ConfirmAsync("Are all the fingers saved in this phone yours?",
                "Every finger saved in this phone's Settings will open your account here. If someone else saved theirs, keep using your PIN.",
                "Yes, turn on", "Cancel"))
        {
            return;
        }

        var on = await RunAsync<bool>((sp, _) => sp.GetRequiredService<FingerprintHandler>().TurnOnAsync(pin));
        await LoadAsync();
        if (on)
        {
            Notify.Show(NoticeKind.Success, "Fingerprint is on.");
        }
    }

    [RelayCommand]
    private async Task TurnOffFingerprintAsync()
    {
        var off = await RunAsync((sp, _) => sp.GetRequiredService<FingerprintHandler>().TurnOffAsync());
        await LoadAsync();
        if (off)
        {
            Notify.Show(NoticeKind.Success, "Fingerprint is off.");
        }
    }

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
        if (!ok)
        {
            return;
        }

        // The finger was tied to the old PIN and would be refused at the next sign-in, so say it now.
        var hadFingerprint = IsFingerprintOn;
        if (hadFingerprint)
        {
            await RunAsync((sp, _) => sp.GetRequiredService<FingerprintHandler>().TurnOffAsync());
            await LoadAsync();
        }

        Notify.Show(NoticeKind.Success, hadFingerprint ? "PIN changed. Turn fingerprint on again with the new PIN." : "PIN changed.");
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
