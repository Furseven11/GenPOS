using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Updates;

namespace UniversalPOS.App.Services.Updates;

/// <summary>Starts the downloaded installer: Android's package installer, or the Windows setup.</summary>
public interface IUpdateInstaller
{
    /// <summary>
    /// Opens the installer for the verified file. Returns false (with a message for the user) when this device first needs
    /// a setting changed, e.g. Android's "Install unknown apps" for TindahanMate POS.
    /// </summary>
    Task<(bool Started, string? Message)> InstallAsync(string path);
}

/// <summary>
/// App updates (docs/DEVELOPMENT.md §6c). When the device is online it checks the update server soon after start and
/// then every few hours, and Home shows "Update available". Nothing is installed without a tap, selling is never
/// blocked, and every download is checked against the SHA-256 in the manifest before it is opened.
/// </summary>
public sealed partial class UpdateCenter : ObservableObject
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);
    private static readonly TimeSpan MinGap = TimeSpan.FromMinutes(30);

    private readonly IServiceProvider _services;
    private readonly IAppEnvironment _environment;
    private readonly IUpdateInstaller _installer;
    private readonly INavigator _navigator;
    private readonly ILogger<UpdateCenter> _log;
    private IDispatcherTimer? _timer;
    private DateTimeOffset _lastCheck = DateTimeOffset.MinValue;
    private string? _dismissedVersion;

    public UpdateCenter(IServiceProvider services, IAppEnvironment environment, IUpdateInstaller installer, INavigator navigator,
        ILogger<UpdateCenter> log)
    {
        _services = services;
        _environment = environment;
        _installer = installer;
        _navigator = navigator;
        _log = log;
    }

    /// <summary>The update on offer, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable), nameof(ShowBanner), nameof(OfferTitle), nameof(OfferNotes), nameof(HasNotes))]
    public partial UpdateOffer? Offer { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBanner))]
    public partial bool IsDismissed { get; set; }

    /// <summary>"Checking…", "Up to date (checked 2:15 PM)", "Offline: will check again later", …</summary>
    [ObservableProperty]
    public partial string Status { get; set; } = "Not checked yet.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand), nameof(InstallCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>Download progress 0–1 while installing.</summary>
    [ObservableProperty]
    public partial double DownloadProgress { get; set; }

    public bool IsIdle => !IsBusy;

    public bool IsAvailable => Offer is not null;

    /// <summary>Home banner: an update is waiting and the user has not pressed Later (a required one always shows).</summary>
    public bool ShowBanner => Offer is not null && (!IsDismissed || Offer.Required);

    public string OfferTitle => Offer is null
        ? string.Empty
        : Offer.Required
            ? $"Update required: version {Offer.Version}"
            : $"Update available: version {Offer.Version}";

    public string? OfferNotes => Offer?.Notes;

    public bool HasNotes => !string.IsNullOrEmpty(Offer?.Notes);

    /// <summary>Starts the schedule (once). Checks only when the device reports an internet connection.</summary>
    public void Start(IDispatcher dispatcher)
    {
        if (_timer is not null)
        {
            return;
        }

        _timer = dispatcher.CreateTimer();
        _timer.Interval = FirstCheck;
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = Every;
            await CheckAsync(manual: false);
        };
        _timer.Start();

        Connectivity.Current.ConnectivityChanged += (_, e) =>
        {
            if (e.NetworkAccess == NetworkAccess.Internet && DateTimeOffset.UtcNow - _lastCheck > MinGap)
            {
                dispatcher.Dispatch(() => _ = CheckAsync(manual: false));
            }
        };
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task CheckNowAsync() => CheckAsync(manual: true);

    [RelayCommand]
    private void Later()
    {
        _dismissedVersion = Offer?.Version;
        IsDismissed = true;
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task InstallAsync()
    {
        if (Offer is not { } offer)
        {
            return;
        }

        var restart = _environment.Platform == UniversalPOS.Domain.Devices.DevicePlatform.Windows
            ? AppEdition.ProductName + " will close, install the update and open again."
            : $"Android will ask you to confirm the install. {AppEdition.ProductName} then restarts.";
        if (!await _navigator.ConfirmAsync($"Install version {offer.Version}?",
                $"{restart} Finish any sale in progress first. Your data stays on this device.", "Install", "Not now"))
        {
            return;
        }

        IsBusy = true;
        DownloadProgress = 0;
        try
        {
            Status = $"Downloading version {offer.Version}…";
            var progress = new Progress<double>(p => MainThread.BeginInvokeOnMainThread(() => DownloadProgress = p));
            var downloader = _services.GetRequiredService<IUpdatePackageDownloader>();
            var path = await Task.Run(() => downloader.DownloadAsync(offer, progress));
            Status = "Download checked. Opening the installer…";
            var (started, message) = await _installer.InstallAsync(path);
            Status = started ? "Installing…" : message ?? "The installer could not be opened.";
            if (!started && message is not null)
            {
                await _navigator.AlertAsync("One more step", message);
            }
        }
        catch (UpdateIntegrityException ex)
        {
            Status = "The download was damaged and has been deleted. Try again.";
            _log.LogWarning(ex, "Update download failed verification for {Version}", offer.Version);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Status = "Could not download the update. Check the internet connection and try again.";
            _log.LogWarning(ex, "Update download failed for {Version}", offer.Version);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CheckAsync(bool manual)
    {
        if (IsBusy)
        {
            return;
        }

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            Status = "Offline: the app checks for updates when it is online.";
            return;
        }

        IsBusy = true;
        if (manual)
        {
            Status = "Checking…";
        }

        try
        {
            var checker = _services.GetRequiredService<UpdateChecker>();
            var result = await Task.Run(() => checker.CheckAsync(_environment.Platform, _environment.AppVersion));
            _lastCheck = DateTimeOffset.UtcNow;
            var at = result.CheckedAt.ToLocalTime().ToString("h:mm tt", System.Globalization.CultureInfo.CurrentCulture);
            switch (result.State)
            {
                case UpdateCheckState.Available:
                    // A newer offer than the one put off with Later shows the banner again.
                    if (result.Offer!.Version != _dismissedVersion)
                    {
                        IsDismissed = false;
                    }

                    Offer = result.Offer;
                    Status = $"Version {result.Offer.Version} is ready to install (checked {at}).";
                    break;
                case UpdateCheckState.UpToDate:
                    Offer = null;
                    Status = $"Up to date (checked {at}).";
                    break;
                case UpdateCheckState.NotConfigured:
                    Status = "Update checks are off in this build.";
                    break;
                case UpdateCheckState.Unreachable:
                    Status = $"Could not reach the update server (checked {at}). The app tries again later.";
                    break;
                default:
                    Status = "The update server's information could not be read. The app tries again later.";
                    _log.LogWarning("Update manifest invalid: {Detail}", result.Detail);
                    break;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
