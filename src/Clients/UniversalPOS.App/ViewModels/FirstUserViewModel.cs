using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Nobody can sign in on this device yet. A device that joined with a device code shows the Owner's own name and username, and the
/// Owner only chooses a PIN and password for this device. A device set up with Sprint 01 creates the Owner here. A store Admin is
/// created only when the cloud has no Owner to download.
/// </summary>
public sealed partial class FirstUserViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    [ObservableProperty]
    public partial string Heading { get; set; } = "Create the owner account";

    [ObservableProperty]
    public partial string Explanation { get; set; } =
        "This account can do everything, including linking the business to a cloud account. Keep the password safe.";

    /// <summary>The business's Owners from the cloud; more than one shows a choice.</summary>
    public ObservableCollection<JoinedOwner> Owners { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOwnerSetup), nameof(IsNewAccount), nameof(OwnerUsername), nameof(OwnerName), nameof(ButtonText))]
    public partial JoinedOwner? Owner { get; set; }

    /// <summary>Set once it is known what to ask; until then only the progress or "Try again" shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewAccount), nameof(ShowRetry))]
    public partial bool IsReady { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRetry))]
    public partial bool LoadFailed { get; set; }

    public bool ShowRetry => LoadFailed && !IsReady;

    public bool IsOwnerSetup => Owner is not null;

    public bool IsNewAccount => IsReady && Owner is null;

    public bool HasSeveralOwners => Owners.Count > 1;

    public string OwnerName => Owner?.DisplayName ?? string.Empty;

    public string OwnerUsername => Owner?.Username ?? string.Empty;

    public string ButtonText => IsOwnerSetup ? "Finish set-up" : "Create account";

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Username { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Pin { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PinConfirm { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PasswordConfirm { get; set; } = string.Empty;

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsReady || IsBusy)
        {
            return;
        }

        LoadFailed = false;
        var joined = await RunAsync((sp, _) => sp.GetRequiredService<FirstUserHandler>().IsJoinedDeviceAsync());
        if (HasError)
        {
            LoadFailed = true;
            return;
        }

        if (joined)
        {
            Heading = "Getting the owner's details";
            Explanation = "This device joined your business. Your products and staff are being downloaded; this can take a minute.";
            var owners = await RunAsync((sp, _) => sp.GetRequiredService<JoinedOwnerHandler>().LoadAsync());
            if (owners is null)
            {
                LoadFailed = true;
                return;
            }

            Owners.Clear();
            foreach (var owner in owners)
            {
                Owners.Add(owner);
            }

            OnPropertyChanged(nameof(HasSeveralOwners));
            Owner = Owners.FirstOrDefault();
            if (Owner is not null)
            {
                Heading = "Set up this device as the owner";
                Explanation = "Choose a PIN and password for this device. They can be the same as on your other devices. "
                              + "They are not sent to the cloud, so each device asks once.";
            }
            else
            {
                Heading = "Create the store admin account";
                Explanation = "The cloud has no owner account for this business yet. This account manages users and settings for this branch.";
            }
        }

        IsReady = true;
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (Pin != PinConfirm)
        {
            ErrorMessage = "The two PINs are not the same.";
            return;
        }

        if (Password != PasswordConfirm)
        {
            ErrorMessage = "The two passwords are not the same.";
            return;
        }

        var ok = await RunAsync(async (sp, _) =>
        {
            if (Owner is { } owner)
            {
                await sp.GetRequiredService<JoinedOwnerHandler>().SetCredentialsAsync(new SetOwnerCredentialsCommand(owner.UserId, Pin, Password));
                return;
            }

            await sp.GetRequiredService<FirstUserHandler>().CreateAsync(new FirstUserInput(Username, DisplayName, Pin, Password));
        });
        if (ok)
        {
            Pin = PinConfirm = Password = PasswordConfirm = string.Empty;
            await navigator.GoToAsync(Routes.SignIn);
        }
    }
}
