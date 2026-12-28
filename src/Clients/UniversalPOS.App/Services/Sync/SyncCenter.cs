using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.App.Services.Sync;

/// <summary>
/// Uploads the outbox in the background (Sprint 10): shortly after start, then every 2 minutes while the app is open,
/// when the network comes back and right after a Z-reading. Selling never waits for it; failures are retried by the
/// upload's own back-off. <see cref="LiveSync"/> does the quick part from version 0.34.0: uploads after each save and downloads what
/// the store's other tills did. Also keeps the Home "not synced" warning up to date.
/// </summary>
public sealed partial class SyncCenter(IServiceProvider services, ISyncService sync, LiveSync live, ILogger<SyncCenter> log) : ObservableObject
{
    public static readonly TimeSpan FirstRun = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(2);

    private IDispatcherTimer? _timer;
    private IDispatcher? _dispatcher;

    /// <summary>Home banner: records are waiting and the last good upload is older than the chosen hours.</summary>
    [ObservableProperty]
    public partial bool ShowWarning { get; set; }

    [ObservableProperty]
    public partial string WarningText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    public void Start(IDispatcher dispatcher)
    {
        if (_timer is not null)
        {
            return;
        }

        _dispatcher = dispatcher;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = FirstRun;
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = Every;
            await RunAsync();
        };
        _timer.Start();
        live.Start();
        Connectivity.Current.ConnectivityChanged += (_, e) =>
        {
            if (e.NetworkAccess is NetworkAccess.Internet or NetworkAccess.ConstrainedInternet or NetworkAccess.Local)
            {
                Kick();
            }
        };
    }

    /// <summary>Starts an upload now in the background (after a Z-reading, a link, or "Sync now").</summary>
    public void Kick() => _ = (_dispatcher is null ? RunAsync() : _dispatcher.DispatchAsync(RunAsync));

    /// <summary>One upload run; returns its result for the Sync screen.</summary>
    public async Task<SyncRunResult> RunAsync()
    {
        IsRunning = true;
        try
        {
            return await sync.SyncNowAsync();
        }
        catch (Exception ex)
        {
            // Never let an upload problem reach the till; the next run tries again.
            log.LogWarning(ex, "Upload run failed");
            return new SyncRunResult(0, 0, 0, "The upload stopped unexpectedly; it will try again.");
        }
        finally
        {
            IsRunning = false;
            await RefreshWarningAsync();
        }
    }

    public async Task RefreshWarningAsync()
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var status = await scope.ServiceProvider.GetRequiredService<SyncStatusHandler>().GetAsync();
            ShowWarning = status.ShowWarning;
            WarningText = status.ShowWarning
                ? $"{status.Pending:N0} record(s) not uploaded for over {status.WarnAfterHours} hours."
                  + (status.LastError is { } e ? $" Last problem: {e}" : string.Empty)
                : string.Empty;
        }
        catch (UniversalPOS.Application.Identity.NotSignedInException)
        {
            ShowWarning = false; // not signed in yet
        }
    }
}
