using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Organization;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.App.ViewModels;

/// <summary>Opens (or creates) the encrypted database, then routes to First-run or Home.</summary>
public sealed partial class StartupViewModel(
    DatabaseInitializer initializer,
    IServiceScopeFactory scopes,
    ILogger<StartupViewModel> logger) : ObservableObject
{
    [ObservableProperty]
    public partial string Status { get; set; } = "Opening local database…";

    [ObservableProperty]
    public partial bool HasError { get; set; }

    public async Task<string?> InitializeAsync()
    {
        try
        {
            await initializer.InitializeAsync();

            await using var scope = scopes.CreateAsyncScope();
            var current = await scope.ServiceProvider.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync();
            return current is null ? AppShell.FirstRunRoute : AppShell.HomeRoute;
        }
        catch (LocalDatabaseKeyMissingException ex)
        {
            logger.LogCritical(ex, "Database key missing");
            Status = ex.Message;
            HasError = true;
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogCritical(ex, "Local database could not be opened");
            Status = "The local database could not be opened. Nothing was deleted. Please contact support.";
            HasError = true;
            return null;
        }
    }
}
