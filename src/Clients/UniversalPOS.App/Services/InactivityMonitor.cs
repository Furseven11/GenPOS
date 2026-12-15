using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.Services;

/// <summary>
/// Locks the session after the configured minutes without a touch or key press (docs/SECURITY.md §2).
/// Platform code calls <see cref="Touch"/> on every input event; a timer and app resume call <see cref="CheckAsync"/>.
/// Uses wall-clock time so time spent asleep or in the background counts.
/// </summary>
public sealed class InactivityMonitor(
    ICurrentSession session,
    IServiceScopeFactory scopes,
    IClock clock,
    ILogger<InactivityMonitor> logger)
{
    private long _lastActivityUtcTicks = DateTimeOffset.UtcNow.UtcTicks;
    private int _autoLockMinutes = 5;
    private IDispatcherTimer? _timer;
    private int _checking;

    public void Touch() => Interlocked.Exchange(ref _lastActivityUtcTicks, clock.UtcNow.UtcTicks);

    public void Start(IDispatcher dispatcher)
    {
        if (_timer is not null)
        {
            return;
        }

        Touch();
        session.Changed += OnSessionChanged;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(10);
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
    }

    public async Task CheckAsync()
    {
        if (session.Current is null || session.IsLocked || Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return;
        }

        try
        {
            var idle = clock.UtcNow - new DateTimeOffset(Interlocked.Read(ref _lastActivityUtcTicks), TimeSpan.Zero);
            if (idle >= TimeSpan.FromMinutes(_autoLockMinutes))
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SignInHandler>().LockAsync();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Never crash the app from the timer; the next tick tries again.
            logger.LogError(ex, "Auto-lock check failed");
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    private async void OnSessionChanged(object? sender, EventArgs e)
    {
        if (session.Current is null || session.IsLocked)
        {
            return;
        }

        Touch();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var settings = await scope.ServiceProvider.GetRequiredService<SecuritySettingsHandler>().GetAsync();
            _autoLockMinutes = settings.AutoLockMinutes;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Could not read the auto-lock setting; keeping {Minutes} minutes", _autoLockMinutes);
        }
    }
}
