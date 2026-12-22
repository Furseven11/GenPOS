using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Devices;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Cloud account: link a business that was started offline (Owner, with a one-time code and the owner password),
/// and check this device's link.
/// </summary>
public sealed partial class CloudAccountViewModel(CommandRunner runner) : PageViewModel(runner)
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLinked))]
    public partial bool IsLinked { get; set; }

    public bool IsNotLinked => !IsLinked;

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
        StatusText = status switch
        {
            { IsReadOnly: true } => "This device was removed from the cloud account and is read-only.",
            { RevokedAt: { } revoked } => $"This device was removed from the cloud account on {revoked.ToLocalTime():g}.",
            { IsLinked: true } => $"Linked{(status.JoinedExistingAccount ? " (joined an existing business)" : string.Empty)}"
                                  + (status.LinkedAt is { } at ? $" since {at.ToLocalTime():g}" : string.Empty)
                                  + (status.LastTokenRefreshAt is { } seen ? $". Last contact {seen.ToLocalTime():g}." : "."),
            _ => "Not linked. The business works offline on this device only.",
        };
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
