using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;

namespace UniversalPOS.Application.Sync;

/// <summary>How fresh the shared stock is, for the screens.</summary>
public sealed class StockSyncState
{
    private long _confirmed;

    /// <summary>When the server last said that this device has everything. Null since the app started: see the saved time.</summary>
    public DateTimeOffset? UpToDateAt => Interlocked.Read(ref _confirmed) is var ticks and > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    /// <summary>Another till's change arrived. Raised on a background thread.</summary>
    public event EventHandler? StockChanged;

    public void Confirm(DateTimeOffset at) => Interlocked.Exchange(ref _confirmed, at.UtcTicks);

    public void RaiseStockChanged() => StockChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Keeps the tills of a store together within seconds (docs/SPRINT-20.md): uploads right after each save, and waits at the server for
/// what the others did. Nothing at the till waits for it, and without internet it only tries again; the full sync every 2 minutes
/// stays as the safety net.
/// </summary>
public sealed class LiveSync(IServiceScopeFactory scopes, SyncPushService sync, OutboxSignal outbox, IDeviceCredentialVault vault, StockSyncState state, IClock clock,
    ILogger<LiveSync> logger) : IAsyncDisposable
{
    /// <summary>A sale and its shift entry, or a few quick saves, go up together.</summary>
    private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan NotLinkedWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OldServerWait = TimeSpan.FromMinutes(10);

    private readonly CancellationTokenSource _stop = new();
    private Task? _loops;
    private bool _disposed;

    public void Start() => _loops ??= Task.WhenAll(Task.Run(() => SendAsync(_stop.Token)), Task.Run(() => ListenAsync(_stop.Token)));

    private async Task SendAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await outbox.WaitAsync(ct);
                await Task.Delay(Gather, ct);
                if (await vault.GetAsync(ct) is not null)
                {
                    await sync.PushAsync(retryNow: false, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning(ex, "Uploading right after a save failed; the next run tries again");
            }
        }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        string? token = null;
        var wait = FirstWait;
        var wasOffline = false;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan pause;
            try
            {
                if (await vault.GetAsync(ct) is null)
                {
                    pause = NotLinkedWait;
                    token = null;
                }
                else
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (scope.ServiceProvider.GetService<ICloudStockApi>() is not { } api)
                    {
                        return;
                    }

                    var answer = await api.WaitForChangesAsync(token, ct);
                    if (wasOffline)
                    {
                        await sync.PushAsync(retryNow: true, ct); // the internet is back: don't wait for the next try
                        wasOffline = false;
                    }

                    if ((answer.Stock || answer.Other) && await sync.PullChangesAsync(answer.Stock, answer.Other, ct) is { } error)
                    {
                        throw new CloudRequestException(string.Empty, 0, error); // the same question again after the wait
                    }

                    token = answer.Token;
                    wait = FirstWait;
                    state.Confirm(clock.UtcNow);
                    continue;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (CloudRequestException ex) when (ex.StatusCode == 404)
            {
                pause = OldServerWait;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogInformation(ex, "Not connected to the other counters of this branch; trying again in {Seconds} s", wait.TotalSeconds);
                wasOffline = true;
                pause = wait;
                wait = wait * 2 > LongestWait ? LongestWait : wait * 2;
            }

            try
            {
                await Task.Delay(pause, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _stop.CancelAsync();
        if (_loops is not null)
        {
            await _loops;
        }

        _stop.Dispose();
    }
}
