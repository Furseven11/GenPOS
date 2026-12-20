namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Runs a submit once, after the user stops typing for a short pause. Every new keystroke restarts the wait, so no
/// request is sent while the user is still typing. The submit runs on the UI thread (the caller's context).
/// </summary>
public sealed class AutoSubmit(Func<Task> submit)
{
    private CancellationTokenSource? _pending;

    /// <summary>Waits <paramref name="delay"/> after the last call, then submits. Zero or less only cancels.</summary>
    public void Restart(TimeSpan delay)
    {
        Cancel();
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        var pending = _pending = new CancellationTokenSource();
        _ = WaitThenSubmitAsync(delay, pending);
    }

    /// <summary>Stops a submit that has not started yet (the user pressed Sign in, or cleared the box).</summary>
    public void Cancel()
    {
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    private async Task WaitThenSubmitAsync(TimeSpan delay, CancellationTokenSource pending)
    {
        try
        {
            await Task.Delay(delay, pending.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (pending.IsCancellationRequested)
            {
                pending.Dispose();
            }
        }

        if (!ReferenceEquals(_pending, pending))
        {
            return;
        }

        _pending = null;
        pending.Dispose();
        await submit();
    }
}

/// <summary>
/// How long the sign-in and lock screens wait after the last key before signing in by themselves. Kept on this device
/// (a slow typist's till can use a longer pause or none). Changed only from Security settings, after the settings
/// save passes its permission check.
/// </summary>
public interface IAutoSignInSettings
{
    /// <summary>The pause; <see cref="TimeSpan.Zero"/> means "only when Enter or Sign in is pressed".</summary>
    TimeSpan Delay { get; set; }
}

public sealed class PreferencesAutoSignInSettings : IAutoSignInSettings
{
    public const int DefaultMilliseconds = 1500;

    private const string Key = "signin.auto_delay_ms";

    /// <summary>Choices offered in Security settings (milliseconds; 0 = off).</summary>
    public static readonly IReadOnlyList<int> Choices = [0, 1000, 1500, 2000];

    public TimeSpan Delay
    {
        get
        {
            var ms = Preferences.Default.Get(Key, DefaultMilliseconds);
            return TimeSpan.FromMilliseconds(Choices.Contains(ms) ? ms : DefaultMilliseconds);
        }
        set => Preferences.Default.Set(Key, (int)Math.Clamp(value.TotalMilliseconds, 0, 5000));
    }
}
