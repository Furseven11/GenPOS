using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>Shown over the current screen when the session locks (button or inactivity).</summary>
public sealed partial class LockViewModel(CommandRunner runner, ICurrentSession session) : PageViewModel(runner)
{
    public PinEntry Pin { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsePin))]
    public partial bool UsePassword { get; set; }

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    public bool UsePin => !UsePassword;

    public string UserName => session.Current?.DisplayName ?? string.Empty;

    public void Refresh()
    {
        Pin.Clear();
        Password = string.Empty;
        UsePassword = false;
        ErrorMessage = null;
        OnPropertyChanged(nameof(UserName));
    }

    [RelayCommand]
    private void TogglePassword()
    {
        UsePassword = !UsePassword;
        Pin.Clear();
        Password = string.Empty;
    }

    /// <summary>The session screens close the lock screen when the session unlocks.</summary>
    [RelayCommand]
    private async Task UnlockAsync()
    {
        var secret = UsePassword ? Password : Pin.Value;
        await RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().ResumeAsync(secret, UsePassword));
        Pin.Clear();
        Password = string.Empty;
    }

    /// <summary>Signs the locked user out so someone else can sign in.</summary>
    [RelayCommand]
    private Task SwitchUserAsync() => RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().SignOutAsync());
}
