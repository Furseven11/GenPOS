using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Identity;
using SecuritySettings = UniversalPOS.Domain.Identity.SecuritySettings;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Offline sign-in: pick your name (or type your username), then enter your PIN. "Use password" is for
/// accounts that have one; it also lets a locked-out Owner back in.
/// <para>
/// Auto sign-in: once the PIN has at least the minimum length (or the password at least 10 characters) and the user
/// stops typing for the pause set in Security settings, one sign-in attempt runs. It goes through the same
/// <see cref="SignInHandler"/> as the button, so wrong attempts still count towards lockout and nothing about the
/// check changes. Enter and the Sign in button still work, and only one attempt runs at a time.
/// </para>
/// </summary>
public sealed partial class SignInViewModel : PageViewModel
{
    private readonly INavigator _navigator;
    private readonly IAutoSignInSettings _autoSettings;
    private readonly AppChrome _chrome;
    private readonly AutoSubmit _auto;
    private int _minPinLength = SecuritySettings.AbsoluteMinPinLength;

    public SignInViewModel(CommandRunner runner, INavigator navigator, IAutoSignInSettings autoSettings, AppChrome chrome)
        : base(runner)
    {
        _navigator = navigator;
        _autoSettings = autoSettings;
        _chrome = chrome;
        _auto = new AutoSubmit(() => SignInCommand.CanExecute(null) ? SignInCommand.ExecuteAsync(null) : Task.CompletedTask);
        Pin.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PinEntry.Value))
            {
                OnSecretTyped(Pin.Value, _minPinLength);
            }
        };
    }

    public ObservableCollection<SignInUser> Users { get; } = [];

    public PinEntry Pin { get; } = new();

    /// <summary>Plays the screen's exit animation before Home opens (set by the page; layout only).</summary>
    public Func<Task>? LeaveAnimation { get; set; }

    /// <summary>"Signs in when you stop typing" under the PIN box, when auto sign-in is on.</summary>
    [ObservableProperty]
    public partial string AutoHint { get; set; } = string.Empty;

    public bool HasAutoHint => AutoHint.Length > 0;

    /// <summary>Staff from the cloud have no PIN on this device until it is set here once.</summary>
    partial void OnSelectedUserChanged(SignInUser? value) => InfoMessage = value is { HasPin: false }
        ? $"{value.DisplayName} has no PIN on this device yet. Sign in as the owner first, then set it in Users."
        : null;

    partial void OnAutoHintChanged(string value) => OnPropertyChanged(nameof(HasAutoHint));

    partial void OnPasswordChanged(string value) => OnSecretTyped(value, SecuritySettings.MinPasswordLength);

    partial void OnUsernameChanged(string value) => _auto.Cancel();

    /// <summary>Whether this phone can read a finger, and whose it opens here (one user per device).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFingerprint), nameof(ShowFingerprintName), nameof(FingerprintName))]
    public partial FingerprintState Fingerprint { get; set; } = FingerprintState.None;

    /// <summary>
    /// The round button beside Sign in. Also shown while nobody turned fingerprint on yet (a tap says how), but not on
    /// the PIN of somebody else than the user it opens.
    /// </summary>
    public bool ShowFingerprint => Fingerprint.IsSupported
        && (Fingerprint.UserId is null || !UseTiles || Fingerprint.IsOnFor(SelectedUser?.Id));

    /// <summary>The button under the names, for the user who turned it on.</summary>
    public bool ShowFingerprintName => ShowTiles && Users.Any(u => Fingerprint.IsOnFor(u.Id));

    public string FingerprintName => $"Fingerprint: {Fingerprint.DisplayName}";

    /// <summary>Starts (or restarts) the pause before auto sign-in; typing again clears the last error.</summary>
    private void OnSecretTyped(string secret, int minimumLength)
    {
        if (secret.Length > 0 && HasError)
        {
            ErrorMessage = null;
        }

        var ready = secret.Length >= minimumLength && !IsBusy && ShowCredentials
                    && (UseTiles ? SelectedUser is not null : !string.IsNullOrWhiteSpace(Username));
        if (ready)
        {
            _auto.Restart(_autoSettings.Delay);
        }
        else
        {
            _auto.Cancel();
        }
    }

    [ObservableProperty]
    public partial string StoreName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTiles), nameof(ShowCredentials), nameof(ShowFingerprint), nameof(ShowFingerprintName))]
    public partial bool UseTiles { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTiles), nameof(ShowCredentials), nameof(SelectedName), nameof(ShowFingerprint), nameof(ShowFingerprintName))]
    public partial SignInUser? SelectedUser { get; set; }

    [ObservableProperty]
    public partial string Username { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsePin))]
    public partial bool UsePassword { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    public bool UsePin => !UsePassword;

    /// <summary>Tiles are shown until a name is picked.</summary>
    public bool ShowTiles => UseTiles && SelectedUser is null;

    public bool ShowCredentials => !UseTiles || SelectedUser is not null;

    public bool ShowUsernameBox => !UseTiles;

    public string SelectedName => SelectedUser?.DisplayName ?? string.Empty;

    public async Task LoadAsync()
    {
        Reset();
        var loaded = await RunAsync(async (sp, _) =>
        {
            var settings = await sp.GetRequiredService<SecuritySettingsHandler>().GetAsync();
            var users = await sp.GetRequiredService<UserManagementHandler>().ListForSignInAsync();
            var business = await sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync();
            var fingerprint = await sp.GetRequiredService<FingerprintHandler>().GetStateAsync();
            return (settings.SignInStyle, users, business?.BranchName, settings.MinPinLength, fingerprint);
        });

        _minPinLength = Math.Max(loaded.MinPinLength, SecuritySettings.AbsoluteMinPinLength);
        AutoHint = _autoSettings.Delay > TimeSpan.Zero ? "Signs in by itself when you stop typing." : string.Empty;
        UseTiles = loaded.SignInStyle != SignInStyle.Username;
        OnPropertyChanged(nameof(ShowUsernameBox));
        StoreName = loaded.BranchName ?? string.Empty;
        Users.Clear();
        foreach (var user in loaded.users ?? [])
        {
            Users.Add(user);
        }

        Fingerprint = loaded.fingerprint ?? FingerprintState.None;
        OnPropertyChanged(nameof(ShowFingerprintName));
    }

    /// <summary>A tap on a name (phone screen; the card on larger screens binds the list's selection).</summary>
    [RelayCommand]
    private void ChooseUser(SignInUser? user) => SelectedUser = user;

    [RelayCommand]
    private void ChooseOtherUser()
    {
        _auto.Cancel();
        SelectedUser = null;
        Pin.Clear();
        Password = string.Empty;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void TogglePassword()
    {
        _auto.Cancel();
        UsePassword = !UsePassword;
        Pin.Clear();
        Password = string.Empty;
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        _auto.Cancel();
        if (IsBusy)
        {
            return;
        }

        var username = UseTiles ? SelectedUser?.Username : Username;
        if (string.IsNullOrWhiteSpace(username))
        {
            ErrorMessage = UseTiles ? "Choose your name first." : "Type your username.";
            return;
        }

        var secret = UsePassword ? Password : Pin.Value;
        var usePassword = UsePassword;
        if (secret.Length == 0)
        {
            ErrorMessage = usePassword ? "Type your password." : "Enter your PIN.";
            return;
        }

        // Too short to be any valid PIN: say so without using up one of the user's attempts.
        if (!usePassword && secret.Length < SecuritySettings.AbsoluteMinPinLength)
        {
            ErrorMessage = $"Your PIN has at least {SecuritySettings.AbsoluteMinPinLength} digits.";
            return;
        }

        var ok = await RunAsync(async (sp, _) =>
        {
            var handler = sp.GetRequiredService<SignInHandler>();
            var session = usePassword
                ? await handler.SignInWithPasswordAsync(username, secret)
                : await handler.SignInWithPinAsync(username, secret);
            return session is not null;
        });

        if (!ok)
        {
            // Clear the box so the user can type again at once; the message stays until they do.
            var message = ErrorMessage;
            Pin.Clear();
            Password = string.Empty;
            ErrorMessage = message;
            return;
        }

        await OpenHomeAsync();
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

        if (Fingerprint.UserId is null)
        {
            InfoMessage = HowToTurnOnFingerprint;
            return;
        }

        var owner = Users.FirstOrDefault(u => Fingerprint.IsOnFor(u.Id));
        var session = await RunAsync((sp, _) => sp.GetRequiredService<FingerprintHandler>().SignInAsync());
        if (session is not null)
        {
            await OpenHomeAsync();
            return;
        }

        var message = ErrorMessage;
        if (UseTiles)
        {
            SelectedUser ??= owner;
        }

        var state = await RunAsync((sp, _) => sp.GetRequiredService<FingerprintHandler>().GetStateAsync());
        Fingerprint = state ?? FingerprintState.None;
        ErrorMessage = message;
    }

    internal const string HowToTurnOnFingerprint =
        "Fingerprint is not on yet. Use your PIN now, then tap your initials at the top and choose \"PIN, password and fingerprint\".";

    private async Task OpenHomeAsync()
    {
        Pin.Clear();
        Password = string.Empty;

        // Signed in: load the store, user and menu rights first, then fade into Home (no half-filled frame).
        IsBusy = true;
        try
        {
            await _chrome.RefreshAsync();
            _chrome.PlayEntrance = true;
            if (LeaveAnimation is { } leave)
            {
                await leave();
            }

            await _navigator.GoToAsync(Routes.Home);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Reset()
    {
        _auto.Cancel();
        SelectedUser = null;
        Username = string.Empty;
        UsePassword = false;
        Password = string.Empty;
        Pin.Clear();
        ErrorMessage = null;
    }
}
