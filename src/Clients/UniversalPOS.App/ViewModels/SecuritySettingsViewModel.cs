using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>Steppers bind to double, so the values are whole numbers held as double. Lockout, auto-lock, PIN length, approval lifetime and sign-in screen style.</summary>
public sealed partial class SecuritySettingsViewModel(CommandRunner runner) : PageViewModel(runner)
{
    public IReadOnlyList<string> SignInStyles { get; } = ["Tiles with names", "Type username"];

    [ObservableProperty]
    public partial double MaxFailedAttempts { get; set; } = 5;

    [ObservableProperty]
    public partial double AutoLockMinutes { get; set; } = 5;

    [ObservableProperty]
    public partial double MinPinLength { get; set; } = 6;

    [ObservableProperty]
    public partial double ApprovalValidSeconds { get; set; } = 120;

    [ObservableProperty]
    public partial double RevokedGraceHours { get; set; } = 24;

    [ObservableProperty]
    public partial int SignInStyleIndex { get; set; }

    public async Task LoadAsync()
    {
        var s = await RunAsync((sp, _) => sp.GetRequiredService<SecuritySettingsHandler>().GetAsync());
        if (s is null)
        {
            return;
        }

        MaxFailedAttempts = s.MaxFailedAttempts;
        AutoLockMinutes = s.AutoLockMinutes;
        MinPinLength = s.MinPinLength;
        ApprovalValidSeconds = s.ApprovalValidSeconds;
        RevokedGraceHours = s.RevokedGraceHours;
        SignInStyleIndex = s.SignInStyle == SignInStyle.Username ? 1 : 0;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var style = SignInStyleIndex == 1 ? SignInStyle.Username : SignInStyle.UserTiles;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<SecuritySettingsHandler>().UpdateAsync(
                new UpdateSecuritySettingsCommand((int)MaxFailedAttempts, (int)AutoLockMinutes, (int)MinPinLength,
                    (int)ApprovalValidSeconds, (int)RevokedGraceHours, style, approvalId))))
        {
            InfoMessage = "Settings saved.";
        }
    }
}
