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
    ILogger<StartupViewModel> logger) : ObservableObject
{
    /// <summary>Set when this start finished restoring a backup file; the start page shows it once.</summary>
    public string? RestoreMessage { get; private set; }

    /// <summary>What went wrong; only shown with <see cref="HasError"/>.</summary>
    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasError { get; set; }

    public async Task<string?> InitializeAsync()
    {
        // Off the UI thread: SQLite does its work synchronously even through async calls, and opening the encrypted database
        // there would freeze the loading screen.
        var (route, error) = await Task.Run(OpenAsync);
        if (error is not null)
        {
            Status = error;
            HasError = true;
        }

        return route;
    }

    private async Task<(string? Route, string? Error)> OpenAsync()
    {
        try
        {
            await initializer.InitializeAsync();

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
            return (null, "The local database could not be opened. Nothing was deleted. Please contact support.");
        }
    }
}
