using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using SecuritySettings = UniversalPOS.Domain.Identity.SecuritySettings;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Shown over the current screen when the session locks (button or inactivity). Unlocks by itself after a short pause
/// once the PIN is long enough, like the sign-in screen (see <see cref="SignInViewModel"/>); wrong attempts still count.
/// </summary>
public sealed partial class LockViewModel : PageViewModel
{
    private readonly ICurrentSession _session;
    private readonly IAutoSignInSettings _autoSettings;
    private readonly AutoSubmit _auto;
    private int _minPinLength = SecuritySettings.AbsoluteMinPinLength;

    public LockViewModel(CommandRunner runner, ICurrentSession session, IAutoSignInSettings autoSettings)
        : base(runner)
    {
        _session = session;
        _autoSettings = autoSettings;
        _auto = new AutoSubmit(() => UnlockCommand.CanExecute(null) ? UnlockCommand.ExecuteAsync(null) : Task.CompletedTask);
        Pin.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PinEntry.Value))
            {
                OnSecretTyped(Pin.Value, _minPinLength);
            }
        };
    }

    public PinEntry Pin { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsePin))]
    public partial bool UsePassword { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AutoHint { get; set; } = string.Empty;

    public bool HasAutoHint => AutoHint.Length > 0;

    public bool UsePin => !UsePassword;

    /// <summary>Shown when the finger opens this user, or while nobody turned it on yet (a tap says how).</summary>
    [ObservableProperty]
    public partial bool ShowFingerprint { get; set; }

    private FingerprintState _fingerprint = FingerprintState.None;

    public string UserName => _session.Current?.DisplayName ?? string.Empty;

    partial void OnAutoHintChanged(string value) => OnPropertyChanged(nameof(HasAutoHint));

    partial void OnPasswordChanged(string value) => OnSecretTyped(value, SecuritySettings.MinPasswordLength);

    public void Refresh()
    {
        _auto.Cancel();
        Pin.Clear();
        Password = string.Empty;
        UsePassword = false;
        ErrorMessage = null;
        InfoMessage = null;
        ShowFingerprint = false;
        AutoHint = _autoSettings.Delay > TimeSpan.Zero ? "Unlocks by itself when you stop typing." : string.Empty;
        OnPropertyChanged(nameof(UserName));
        _ = LoadPinRuleAsync();
        _ = LoadFingerprintAsync();
    }

    private async Task LoadFingerprintAsync()
    {
        var (state, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<FingerprintHandler>().GetStateAsync());
        _fingerprint = state ?? FingerprintState.None;
        ShowFingerprint = _fingerprint.IsSupported && (_fingerprint.UserId is null || _fingerprint.IsOnFor(_session.Current?.UserId));
    }

    private async Task LoadPinRuleAsync()
    {
        var (settings, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<SecuritySettingsHandler>().GetAsync());
        if (settings is not null)
        {
            _minPinLength = Math.Max(settings.MinPinLength, SecuritySettings.AbsoluteMinPinLength);
        }
    }

    private void OnSecretTyped(string secret, int minimumLength)
    {
        if (secret.Length > 0 && HasError)
        {
            ErrorMessage = null;
        }

        if (secret.Length >= minimumLength && !IsBusy)
        {
            _auto.Restart(_autoSettings.Delay);
        }
        else
        {
            _auto.Cancel();
        }
    }

    [RelayCommand]
    private void TogglePassword()
    {
        _auto.Cancel();
        UsePassword = !UsePassword;
        Pin.Clear();
        Password = string.Empty;
    }

    /// <summary>The session screens close the lock screen when the session unlocks.</summary>
    [RelayCommand]
    private async Task UnlockAsync()
    {
        _auto.Cancel();
        if (IsBusy)
        {
            return;
        }

        var secret = UsePassword ? Password : Pin.Value;
        if (secret.Length == 0)
        {
            ErrorMessage = UsePassword ? "Type your password." : "Enter your PIN.";
            return;
        }

        if (!UsePassword && secret.Length < SecuritySettings.AbsoluteMinPinLength)
        {
            ErrorMessage = $"Your PIN has at least {SecuritySettings.AbsoluteMinPinLength} digits.";
            return;
        }

        var usePassword = UsePassword;
        var ok = await RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().ResumeAsync(secret, usePassword));
        var message = ErrorMessage;
        Pin.Clear();
        Password = string.Empty;
        ErrorMessage = ok ? null : message;
    }

    /// <summary>The phone's own fingerprint window. Closing it, or a refusal, leaves the user at the PIN.</summary>
    [RelayCommand]
    private async Task UseFingerprintAsync()
    {
        _auto.Cancel();
        if (IsBusy)
        {
            return;
        }

        if (_fingerprint.UserId is null)
        {
            InfoMessage = SignInViewModel.HowToTurnOnFingerprint;
            return;
        }

        if (!await RunAsync<bool>((sp, _) => sp.GetRequiredService<FingerprintHandler>().ResumeAsync()))
        {
            await LoadFingerprintAsync();
        }
    }

    /// <summary>Signs the locked user out so someone else can sign in.</summary>
    [RelayCommand]
    private Task SwitchUserAsync()
    {
        _auto.Cancel();
        return RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().SignOutAsync());
    }
}
