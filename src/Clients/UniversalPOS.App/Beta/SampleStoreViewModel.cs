using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;
using UniversalPOS.SampleStore;

namespace UniversalPOS.App.Beta;

/// <summary>"Fill with a sample store" on the Beta app's first screen (docs/BETA.md).</summary>
public sealed partial class SampleStoreViewModel(CommandRunner runner, INavigator navigator, IAppEnvironment environment,
    SqliteDatabaseOptions database, ILocalKeyStore keys) : PageViewModel(runner)
{
    [ObservableProperty]
    public partial double Done { get; set; }

    [ObservableProperty]
    public partial string Step { get; set; } = string.Empty;

    [RelayCommand]
    private async Task FillAsync()
    {
        // Made on the UI thread, so its reports come back to it.
        var progress = new Progress<SampleProgress>(p => (Step, Done) = (p.Step, p.Done));
        DeviceDisplay.Current.KeepScreenOn = true;
        SampleStoreResult? result;
        try
        {
            // Off the UI thread: SQLite works synchronously even through async calls.
            result = await RunAsync((_, _) => Task.Run(() => SampleStoreBuilder.BuildAsync(database, keys, environment.DeviceName,
                environment.Platform, environment.AppVersion, DateTimeOffset.UtcNow, progress)));
        }
        finally
        {
            DeviceDisplay.Current.KeepScreenOn = false;
        }

        if (result is null)
        {
            return;
        }

        StoreModulesViewModel.AskOnce = false; // the sample store already has every kind of business on
        await navigator.AlertAsync("The sample store is ready",
            $"{result.Products} products, {result.Customers} customers owing ₱{result.Utang:N2} in all, and {result.Sales} sales in the last {SampleStoreBuilder.DaysOfSales} days.\n\n"
            + $"Sign in as {SampleStoreBuilder.OwnerUsername}, {SampleStoreBuilder.ManagerUsername} or {SampleStoreBuilder.CashierUsername}. The PIN of all three is {SampleStoreBuilder.Pin}.");
        await navigator.GoToAsync(Routes.SignIn);
    }
}
