using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Cloud account: link a business that was started offline (Owner, with a one-time code and the owner password),
/// and check this device's link.
/// </summary>
public sealed partial class CloudAccountViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session)
    : PageViewModel(runner)
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLinked))]
    [NotifyPropertyChangedFor(nameof(CanCheck))]
    public partial bool IsLinked { get; set; }

    /// <summary>The business is in the cloud, but this device needs a new device code to sign in again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLinked))]
    [NotifyPropertyChangedFor(nameof(CanCheck))]
    public partial bool NeedsReconnect { get; set; }

    public bool IsNotLinked => !IsLinked && !NeedsReconnect;

    public bool CanCheck => IsLinked && !NeedsReconnect;

    /// <summary>Only an owner transfers or resets a device.</summary>
    public bool IsOwner => session.Current?.IsOwner == true;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    /// <summary>"Plan: Free trial, until … For 1 store and 1 device. Not included: …" (Sprint 11).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan))]
    public partial string? PlanText { get; set; }

    public bool HasPlan => PlanText is not null;

    [ObservableProperty]
    public partial string ActivationCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OwnerPassword { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var status = await RunAsync((sp, _) => sp.GetRequiredService<DeviceCloudLinkHandler>().GetStatusAsync());
        if (status is null)
        {
            return;
        }

        var plan = await RunAsync((sp, _) => sp.GetRequiredService<UniversalPOS.Application.Licensing.LicenceStatusHandler>().GetAsync());
        PlanText = plan is null ? null : plan.Summary + (plan.Notice is null ? string.Empty : $"\n{plan.NoticeTitle}. {plan.Notice}");
        IsLinked = status.IsLinked;
        NeedsReconnect = status.NeedsReconnect;
        StatusText = status switch
        {
            { RevokedAt: { } refused } => $"{RefusedText(status)}\nFirst refused {refused.ToLocalTime():MMM d, h:mm tt}.",
            { NeedsReconnect: true } => "This device's cloud sign-in has ended. Selling still works. Reconnect it to upload again.",
            { IsLinked: true } => $"Linked{(status.JoinedExistingAccount ? " (joined an existing business)" : string.Empty)}"
                                  + (status.LinkedAt is { } at ? $" since {at.ToLocalTime():g}" : string.Empty)
                                  + (status.LastTokenRefreshAt is { } seen ? $". Last contact {seen.ToLocalTime():g}." : "."),
            _ => "Not linked. The business works offline on this device only.",
        };
    }

    /// <summary>Why the cloud refuses this device and until when it can sell (also on Home).</summary>
    public static string RefusedText(CloudLinkStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        var why = status.SignInBroken
            ? "This device's cloud sign-in stopped working."
            : "This device was removed from the cloud account.";
        return status switch
        {
            { IsReadOnly: true } => $"{why} It is read-only until the owner reconnects it.",
            { ReadOnlyAt: { } at } => $"{why} Reconnect it before {at.ToLocalTime():MMM d, h:mm tt}, or it becomes read-only.",
            _ => why,
        };
    }

    [RelayCommand]
    private async Task ReconnectAsync()
    {
        var code = ActivationCode;
        var password = OwnerPassword;
        var ok = await RunAsync((sp, _) =>
            sp.GetRequiredService<DeviceCloudLinkHandler>().ReconnectAsync(new ReconnectDeviceCommand(code, password)));
        OwnerPassword = string.Empty;
        if (ok)
        {
            ActivationCode = string.Empty;
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Reconnected. Waiting records will upload when the device is online.");
        }
    }

    [RelayCommand]
    private async Task LinkAsync()
    {
        var code = ActivationCode;
        var password = OwnerPassword;
        var ok = await RunAsync((sp, _) =>
            sp.GetRequiredService<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand(code, password)));
        OwnerPassword = string.Empty;
        if (ok)
        {
            ActivationCode = string.Empty;
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Linked. Changes will upload when the device is online.");
        }
    }

    [RelayCommand]
    private Task OpenTransferAsync() => navigator.GoToAsync(Routes.DeviceTransfer);

    [RelayCommand]
    private async Task VerifyAsync()
    {
        var status = await RunAsync((sp, _) => sp.GetRequiredService<DeviceCloudLinkHandler>().VerifyAsync());
        if (ErrorMessage is not null)
        {
            await LoadAsync();
            return;
        }

        InfoMessage = status is null ? "This device is not linked." : $"The cloud knows this device: {status.Status}.";
    }
}
