using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Sync;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.App.ViewModels;

/// <summary>Settings › Sync with the cloud (Sprint 10): what is waiting, the last upload, the last problem, Sync now.</summary>
public sealed partial class SyncViewModel(CommandRunner runner, SyncCenter center, INavigator navigator) : PageViewModel(runner)
{
    public SyncCenter Center { get; } = center;

    [ObservableProperty]
    public partial string LinkText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WaitingText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LastUploadText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProblemText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasProblem { get; set; }

    [ObservableProperty]
    public partial string WarnText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLinked { get; set; }

    public async Task LoadAsync()
    {
        var s = await RunAsync((sp, _) => sp.GetRequiredService<SyncStatusHandler>().GetAsync());
        if (s is null)
        {
            return;
        }

        IsLinked = s.IsLinked;
        LinkText = s.IsLinked
            ? "This device uploads its records to the cloud by itself every 2 minutes while the app is open."
            : "Not linked to a cloud account. Records are kept on this device and upload after linking (Settings › Cloud account).";
        WaitingText = s.Pending == 0
            ? "Nothing waiting to upload."
            : $"{s.Pending:N0} record(s) waiting" + (s.OldestPendingAt is { } o ? $", oldest from {o.ToLocalTime():g}." : ".");
        if (s.Rejected > 0)
        {
            WaitingText += $" {s.Rejected:N0} refused by the cloud and kept on this device" + (s.LastRejectError is { } r ? $" ({r})." : ".");
        }

        if (s.WaitingDownloads > 0)
        {
            WaitingText += $" {s.WaitingDownloads:N0} downloaded record(s) (products, prices, customers, users and so on) are waiting"
                           + (s.WaitingDownloadReason is { } why ? $": {why}" : ".");
        }

        LastUploadText = (s.LastSuccessAt is { } ok ? $"Last complete upload: {ok.ToLocalTime():g}." : "No complete upload yet.")
                         + (s.LastAttemptAt is { } at ? $" Last try: {at.ToLocalTime():g}." : string.Empty);
        ProblemText = s.LastError ?? string.Empty;
        HasProblem = s.LastError is not null;
        WarnText = $"Warn on Home after {s.WarnAfterHours} hours without an upload";
    }

    [RelayCommand]
    private async Task SyncNowAsync()
    {
        IsBusy = true;
        try
        {
            var result = await Center.RunAsync();
            if (result.Error is null)
            {
                Notify.Show(NoticeKind.Success, result.Pushed == 0 && result.Pulled == 0 ? "Up to date."
                    : $"Uploaded {result.Pushed:N0}, downloaded {result.Pulled:N0} record(s).");
            }
            else
            {
                Notify.Show(NoticeKind.Warning, result.Error);
            }
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync();
    }

    [RelayCommand]
    private async Task ChangeWarningAsync()
    {
        var choices = SyncStatusHandler.WarnChoices.Select(h => $"{h} hours").ToArray();
        var pick = await navigator.ChooseAsync("Warn when not synced for", choices);
        if (pick is null)
        {
            return;
        }

        var hours = int.Parse(pick.Split(' ')[0], CultureInfo.InvariantCulture);
        if (await RunAsync((sp, _) => sp.GetRequiredService<SyncStatusHandler>().SetWarningAsync(new SetSyncWarningCommand(hours))))
        {
            await LoadAsync();
            await Center.RefreshWarningAsync();
        }
    }
}
