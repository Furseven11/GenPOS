using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>Home: who is signed in, the menu they may use, sync status and the scanner test.</summary>
public sealed partial class HomeViewModel : PageViewModel, IDisposable
{
    private readonly ICloudHealthProbe _health;
    private readonly KeyboardWedgeScanner _scanner;
    private readonly ICurrentSession _session;
    private readonly INavigator _navigator;
    private readonly IUiDispatcher _dispatcher;

    public HomeViewModel(CommandRunner runner, ICloudHealthProbe health, KeyboardWedgeScanner scanner,
        ICurrentSession session, INavigator navigator, IUiDispatcher dispatcher)
        : base(runner)
    {
        _health = health;
        _scanner = scanner;
        _session = session;
        _navigator = navigator;
        _dispatcher = dispatcher;
        _scanner.BarcodeScanned += OnBarcodeScanned;
    }

    [ObservableProperty]
    public partial string BusinessName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BranchName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UserName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int PendingOutboxCount { get; set; }

    [ObservableProperty]
    public partial string ApiStatus { get; set; } = "Checking…";

    [ObservableProperty]
    public partial bool IsApiReachable { get; set; }

    [ObservableProperty]
    public partial string? CloudWarning { get; set; }

    [ObservableProperty]
    public partial string ScanInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LastScan { get; set; } = "—";

    // Menu visibility only; every command re-checks the permission in the Application layer.
    [ObservableProperty]
    public partial bool CanManageUsers { get; set; }

    /// <summary>May unlock users but not manage them (Manager): gets the "Unlock users" screen.</summary>
    [ObservableProperty]
    public partial bool CanOnlyUnlockUsers { get; set; }

    [ObservableProperty]
    public partial bool CanManageRoles { get; set; }

    [ObservableProperty]
    public partial bool CanManageBusiness { get; set; }

    [ObservableProperty]
    public partial bool CanEditSettings { get; set; }

    [ObservableProperty]
    public partial bool CanViewAudit { get; set; }

    [ObservableProperty]
    public partial bool CanLinkAccount { get; set; }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var current = _session.Current;
        UserName = current?.DisplayName ?? string.Empty;
        CanManageUsers = current?.Has(Permissions.UsersManage) == true;
        CanOnlyUnlockUsers = !CanManageUsers && current?.Has(Permissions.SecurityUnlockUser) == true;
        CanManageRoles = current?.Has(Permissions.RolesManage) == true;
        CanManageBusiness = current?.Has(Permissions.BusinessEdit) == true || current?.Has(Permissions.BranchesManage) == true;
        CanEditSettings = current?.Has(Permissions.SettingsEdit) == true;
        CanViewAudit = current?.Has(Permissions.AuditView) == true;
        CanLinkAccount = current?.Has(Permissions.BusinessLink) == true;

        var loaded = await RunAsync(async (sp, _) =>
        {
            var summary = await sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync();
            var link = await sp.GetRequiredService<DeviceCloudLinkHandler>().GetStatusAsync();
            return (summary, link);
        });
        if (loaded.summary is not null)
        {
            BusinessName = loaded.summary.BusinessName;
            BranchName = loaded.summary.BranchName;
            PendingOutboxCount = loaded.summary.PendingOutboxCount;
        }

        CloudWarning = loaded.link switch
        {
            { IsReadOnly: true } => "This device was removed from the cloud account. It is now read-only. Contact the owner.",
            { RevokedAt: not null } => "This device was removed from the cloud account. It becomes read-only soon. Contact the owner.",
            _ => null,
        };

        ApiStatus = "Checking…";
        var result = await _health.CheckAsync();
        IsApiReachable = result.IsReachable;
        ApiStatus = result.State switch
        {
            CloudReachabilityState.Reachable => "Online — cloud API reachable",
            CloudReachabilityState.ApiUnhealthy => "Cloud API is up but not healthy",
            CloudReachabilityState.NotConfigured => "Cloud API address not configured",
            _ => "Offline — working locally",
        };
    }

    [RelayCommand]
    private Task GoAsync(string route) => _navigator.GoToAsync(route);

    /// <summary>The session screens show the lock screen when the session locks.</summary>
    [RelayCommand]
    private Task LockAsync() => RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().LockAsync());

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (await _navigator.ConfirmAsync("Sign out", "Sign out of this device?"))
        {
            await RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().SignOutAsync());
        }
    }

    /// <summary>Keyboard-wedge scanners "type" the code and press Enter in the focused field.</summary>
    [RelayCommand]
    private void SubmitScan()
    {
        _scanner.Submit(ScanInput);
        ScanInput = string.Empty;
    }

    private void OnBarcodeScanned(object? sender, BarcodeScannedEventArgs e) =>
        _dispatcher.Post(() => LastScan = $"{e.Code}  ({e.Source})");

    public void Dispose() => _scanner.BarcodeScanned -= OnBarcodeScanned;
}
