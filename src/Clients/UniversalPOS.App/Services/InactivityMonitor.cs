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
            if (idle < TimeSpan.FromMinutes(1))
            {
                return; // the shortest setting; nothing to look up while someone is working
            }

            // Read each time: the owner can change it on the portal while somebody is signed in (docs/SPRINT-40.md).
            await using var scope = scopes.CreateAsyncScope();
            var settings = await scope.ServiceProvider.GetRequiredService<SecuritySettingsHandler>().GetAsync();
            if (idle >= TimeSpan.FromMinutes(settings.AutoLockMinutes))
            {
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

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (session.Current is not null && !session.IsLocked)
        {
            Touch();
        }
    }
}
