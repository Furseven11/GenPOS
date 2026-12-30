using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Owner only (docs/SPRINT-45.md): transfers this device to another branch or another account, or resets it. Either way the device leaves
/// its place, starts with an empty database (the old one is kept) and, after a transfer, joins the new place with the same code.
/// </summary>
public sealed partial class DeviceTransferViewModel(CommandRunner runner, INavigator navigator, IAppEnvironment environment, StartupViewModel startup)
    : PageViewModel(runner)
{
    /// <summary>"Now: Counter 1 in Main branch, Azzy Main."</summary>
    [ObservableProperty]
    public partial string NowText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ActivationCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TransferPassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ResetPassword { get; set; } = string.Empty;

    /// <summary>Each message stands beside its own button, so it is seen without scrolling.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferError))]
    public partial string? TransferError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResetError))]
    public partial string? ResetError { get; set; }

    public bool HasTransferError => !string.IsNullOrEmpty(TransferError);

    public bool HasResetError => !string.IsNullOrEmpty(ResetError);

    public async Task LoadAsync()
    {
        if (await RunAsync((sp, _) => sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync()) is { } now)
        {
            NowText = $"Now: {now.CounterName ?? environment.DeviceName} in {now.BranchName}, {now.BusinessName}.";
        }
    }

    [RelayCommand]
    private Task OpenBackupAsync() => navigator.GoToAsync(Routes.Backup);

    [RelayCommand]
    private async Task TransferAsync()
    {
        TransferError = ResetError = null;
        var code = ActivationCode;
        if (string.IsNullOrWhiteSpace(code))
        {
            TransferError = "Type the counter code first.";
            return;
        }

        var command = new LeaveDeviceCommand(code, TransferPassword);
        var plan = await CheckAsync(command);
        if (plan is null)
        {
            TransferError = ErrorMessage;
            return;
        }

        var to = plan.SameBusiness ? plan.ToBranch : $"{plan.ToBranch} of {plan.ToBusiness}";
        if (!await navigator.ConfirmAsync($"Transfer to {to}?",
                $"{plan.DeviceName} leaves {plan.FromBranch} of {plan.FromBusiness} and becomes a new counter in {to}, with its own receipt numbers. "
                + $"Its old sales and stock stay behind. You set your PIN again after this.{Left(plan)}", "Transfer", "Cancel"))
        {
            return;
        }

        if (!await LeaveAsync(command))
        {
            TransferError = ErrorMessage;
            return;
        }

        var joined = await RunAsync((sp, _) => sp.GetRequiredService<DeviceCloudLinkHandler>().JoinAccountAsync(
            new JoinAccountCommand(code, plan.DeviceName, environment.Platform, environment.AppVersion)));
        if (joined)
        {
            await navigator.GoToAsync(Routes.FirstUser);
            return;
        }

        // The old place is left and nothing is lost: joining can be tried again with the same code.
        await navigator.AlertAsync("Almost done", $"{ErrorMessage}\n\nChoose \"Link to account\" and type the code {code} again to finish the transfer to {to}.");
        await navigator.GoToAsync(Routes.FirstRun);
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        TransferError = ResetError = null;
        var command = new LeaveDeviceCommand(null, ResetPassword);
        var plan = await CheckAsync(command);
        if (plan is null)
        {
            ResetError = ErrorMessage;
            return;
        }

        if (!await navigator.ConfirmAsync("Reset this device?",
                $"{plan.DeviceName} leaves {plan.FromBranch} of {plan.FromBusiness} and starts as new, without products, sales or users.{Left(plan)}",
                "Reset", "Cancel"))
        {
            return;
        }

        if (!await LeaveAsync(command))
        {
            ResetError = ErrorMessage;
            return;
        }

        await navigator.GoToAsync(Routes.FirstRun);
    }

    private Task<LeaveDevicePlan?> CheckAsync(LeaveDeviceCommand command) =>
        RunAsync((sp, _) => sp.GetRequiredService<LeaveDeviceHandler>().CheckAsync(command));

    /// <summary>True when the device has left and its new, empty database is open.</summary>
    private async Task<bool> LeaveAsync(LeaveDeviceCommand command)
    {
        if (!await RunAsync((sp, _) => sp.GetRequiredService<LeaveDeviceHandler>().LeaveAsync(command)))
        {
            return false;
        }

        ActivationCode = TransferPassword = ResetPassword = string.Empty;
        await Runner.RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().SignOutAsync());
        using (BeginBusy())
        {
            if (await startup.InitializeAsync() is null)
            {
                ErrorMessage = startup.Status; // the next start of the app tries again
                return false;
            }
        }

        return true;
    }

    /// <summary>What stays behind and can't be found in the cloud.</summary>
    private static string Left(LeaveDevicePlan plan)
    {
        var text = string.Empty;
        if (plan.NotUploaded > 0)
        {
            text += $"\n\nNOT IN THE CLOUD: {plan.NotUploaded:N0} change(s) on this device were never uploaded. They stay only in your backup file and in this device's old data.";
        }

        if (plan.Refused > 0)
        {
            text += $"\n\n{plan.Refused:N0} record(s) were refused by the cloud. They stay only in your backup file and in this device's old data.";
        }

        return plan.StillListed
            ? text + $"\n\nThe owner portal of {plan.FromBusiness} still lists this device. Block it there."
            : text;
    }
}
