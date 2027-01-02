using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Identity;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.App.ViewModels;

/// <summary>Opens (or creates) the encrypted database, then routes to First run, Create first user or Sign in.</summary>
public sealed partial class StartupViewModel(
    DatabaseInitializer initializer,
    IServiceScopeFactory scopes,
    IAppEnvironment environment,
    UniversalPOS.Infrastructure.SelfOrdering.SelfOrderServer selfOrdering,
    UniversalPOS.Infrastructure.StoreOrders.StoreOrderConnection storeOrders,
    ILogger<StartupViewModel> logger) : ObservableObject
{
    /// <summary>Set when this start finished restoring a backup file; the start page shows it once.</summary>
    public string? RestoreMessage { get; private set; }

    /// <summary>What went wrong; only shown with <see cref="HasError"/>.</summary>
    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasError { get; set; }

    /// <summary>What the app is doing now, under the bar of the loading screen.</summary>
    [ObservableProperty]
    public partial string Step { get; set; } = Opening;

    /// <summary>How far it is, 0 to 1; null when the work can't say so, and the bar then only moves.</summary>
    [ObservableProperty]
    public partial double? Done { get; set; }

    internal const string Opening = "Opening your store";

    /// <summary>Shows a step on the loading screen that is not about opening the data.</summary>
    public void Show(string step) => (Step, Done) = (step, null);

    public async Task<string?> InitializeAsync()
    {
        HasError = false;
        Show(Opening);
        var progress = new Progress<OpeningStep>(Show); // made on the UI thread, so its reports come back to it

        // Off the UI thread: SQLite does its work synchronously even through async calls, and opening the encrypted database
        // there would freeze the loading screen.
        var (route, error) = await Task.Run(() => OpenAsync(progress));
        if (error is not null)
        {
            Status = error;
            HasError = true;
        }

        return route;
    }

    /// <summary>
    /// Opens the data again after Transfer, Reset or Restore, on the loading screen. Returns where to go next; null when it could not be opened,
    /// which the loading screen then says. The loading screen comes first and the sign-out second: a sign-out on any other screen opens Sign in,
    /// which then read the data while it was being replaced and could be left as an empty window.
    /// </summary>
    public async Task<string?> ReopenAsync(INavigator navigator, CommandRunner runner)
    {
        ArgumentNullException.ThrowIfNull(navigator);
        ArgumentNullException.ThrowIfNull(runner);
        HasError = false;
        Show(Opening);
        IsReopening = true;
        try
        {
            await navigator.GoToAsync(Routes.Startup);
            await runner.RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().SignOutAsync());
            return await InitializeAsync();
        }
        finally
        {
            IsReopening = false;
        }
    }

    /// <summary>The loading screen is only shown; <see cref="ReopenAsync"/> does the work.</summary>
    public bool IsReopening { get; private set; }

    private void Show(OpeningStep step)
    {
        Step = step.Work switch
        {
            OpeningWork.PuttingAside => "Putting the old data aside",
            OpeningWork.Restoring => "Restoring your data",
            OpeningWork.SavingCopy => "Saving a copy of your data first",
            OpeningWork.Updating when step.Of > 1 => $"Updating your data, step {step.Done + 1} of {step.Of}",
            OpeningWork.Updating => "Updating your data",
            _ => "Checking your data",
        };
        Done = step.Of > 1 ? (double)step.Done / step.Of : null;
    }

    private async Task<(string? Route, string? Error)> OpenAsync(IProgress<OpeningStep> progress)
    {
        try
        {
            await initializer.InitializeAsync(progress);

            await using var scope = scopes.CreateAsyncScope();

            // A backup file restored on the Backup screen: finish it before anything else reads the data (docs/SPRINT-09.md).
            var restored = await scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Backup.PostRestoreHandler>()
                .RunAsync(environment.DeviceName, environment.Platform, environment.AppVersion);
            RestoreMessage = restored is null ? null : UniversalPOS.App.Services.BackupTexts.Restored(restored);

            // Bring data from an older app version up to date (catalog seed, new permissions). No-op when current.
            await scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Catalog.StartupUpgradeHandler>().RunAsync(environment.AppVersion);
            if (await scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Food.SelfOrdering.KioskSetupHandler>().GetAsync() is not null)
            {
                return (Routes.Kiosk, null);
            }

            await storeOrders.RefreshAsync(); // and the branch's QR orders from the internet
            await selfOrdering.RefreshAsync(); // kiosks can order as soon as the till's app is open, also before someone signs in
            var state = await scope.ServiceProvider.GetRequiredService<FirstUserHandler>().GetStartupStateAsync();
            return (state switch
            {
                StartupState.NotSetUp => Routes.FirstRun,
                StartupState.NeedsFirstUser => Routes.FirstUser,
                _ => Routes.SignIn,
            }, null);
        }
        catch (LocalDatabaseKeyMissingException ex)
        {
            logger.LogCritical(ex, "Database key missing");
            return (null, ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogCritical(ex, "Local database could not be opened");
            return (null, "The data on this device could not be opened. Nothing was deleted. Close the app and open it again. If it says the same, contact support.");
        }
    }
}
