using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Offline sign-in: pick your name (or type your username), then enter your PIN. "Use password" is for
/// accounts that have one; it also lets a locked-out Owner back in.
/// </summary>
public sealed partial class SignInViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<SignInUser> Users { get; } = [];

    public PinEntry Pin { get; } = new();

    [ObservableProperty]
    public partial string StoreName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTiles), nameof(ShowCredentials))]
    public partial bool UseTiles { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTiles), nameof(ShowCredentials), nameof(SelectedName))]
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
            return (settings.SignInStyle, users, business?.BranchName);
        });

        UseTiles = loaded.SignInStyle != SignInStyle.Username;
        OnPropertyChanged(nameof(ShowUsernameBox));
        StoreName = loaded.BranchName ?? string.Empty;
        Users.Clear();
        foreach (var user in loaded.users ?? [])
        {
            Users.Add(user);
        }
    }

    [RelayCommand]
    private void ChooseOtherUser()
    {
        SelectedUser = null;
        Pin.Clear();
        Password = string.Empty;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void TogglePassword()
    {
        UsePassword = !UsePassword;
        Pin.Clear();
        Password = string.Empty;
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        var username = UseTiles ? SelectedUser?.Username : Username;
        if (string.IsNullOrWhiteSpace(username))
        {
            ErrorMessage = "Choose your name first.";
            return;
        }

        var secret = UsePassword ? Password : Pin.Value;
        var usePassword = UsePassword;
        var ok = await RunAsync(async (sp, _) =>
        {
            var handler = sp.GetRequiredService<SignInHandler>();
            var session = usePassword
                ? await handler.SignInWithPasswordAsync(username, secret)
                : await handler.SignInWithPinAsync(username, secret);
            return session is not null;
        });

        Pin.Clear();
        Password = string.Empty;
        if (ok)
        {
            await navigator.GoToAsync(Routes.Home);
        }
    }

    private void Reset()
    {
        SelectedUser = null;
        Username = string.Empty;
        UsePassword = false;
        Password = string.Empty;
        Pin.Clear();
        ErrorMessage = null;
    }
}
