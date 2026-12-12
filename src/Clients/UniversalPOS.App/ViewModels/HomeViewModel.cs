using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Hardware;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Organization;

namespace UniversalPOS.App.ViewModels;

/// <summary>Home: business/branch, pending outbox count, API reachability, scanner test.</summary>
public sealed partial class HomeViewModel : ObservableObject, IDisposable
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ICloudHealthProbe _health;
    private readonly KeyboardWedgeScanner _scanner;

    public HomeViewModel(IServiceScopeFactory scopes, ICloudHealthProbe health, KeyboardWedgeScanner scanner)
    {
        _scopes = scopes;
        _health = health;
        _scanner = scanner;
        _scanner.BarcodeScanned += OnBarcodeScanned;
    }

    [ObservableProperty]
    public partial string BusinessName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BranchName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int PendingOutboxCount { get; set; }

    [ObservableProperty]
    public partial string ApiStatus { get; set; } = "Checking…";

    [ObservableProperty]
    public partial bool IsApiReachable { get; set; }

    [ObservableProperty]
    public partial string ScanInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LastScan { get; set; } = "—";

    [RelayCommand]
    public async Task RefreshAsync()
    {
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var summary = await scope.ServiceProvider.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync();
            if (summary is not null)
            {
                BusinessName = summary.BusinessName;
                BranchName = summary.BranchName;
                PendingOutboxCount = summary.PendingOutboxCount;
            }
        }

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

    /// <summary>Keyboard-wedge scanners "type" the code and press Enter in the focused field.</summary>
    [RelayCommand]
    private void SubmitScan()
    {
        _scanner.Submit(ScanInput);
        ScanInput = string.Empty;
    }

    private void OnBarcodeScanned(object? sender, BarcodeScannedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(() => LastScan = $"{e.Code}  ({e.Source})");

    public void Dispose() => _scanner.BarcodeScanned -= OnBarcodeScanned;
}
