using System.Reflection;
using CommunityToolkit.Maui;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Pages;
using UniversalPOS.App.Services;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Infrastructure;
using UniversalPOS.Infrastructure.Sqlite;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Security;

namespace UniversalPOS.App;

public static class MauiProgram
{
    public const string DatabaseFileName = "universalpos.db";

    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit();

        LoadConfiguration(builder.Configuration);

#if DEBUG
        builder.Logging.AddDebug();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
#else
        // Release: warnings and errors only; never log personal data or secrets.
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
#endif

        var services = builder.Services;

        // Core + local database (SQLite file in the app's private data folder).
        services.AddUniversalPosApplication();
        services.AddSingleton<ILocalKeyStore, SecureStorageKeyStore>();
        services.AddUniversalPosSqlite(new SqliteDatabaseOptions
        {
            DatabasePath = Path.Combine(FileSystem.AppDataDirectory, DatabaseFileName),
        });

        // Cloud API (reachability only in Sprint 01).
        var apiBase = builder.Configuration["ApiBaseUrl"];
        services.AddUniversalPosCloudClient(Uri.TryCreate(apiBase, UriKind.Absolute, out var uri) ? uri : null);

        // Hardware: generic implementations until the ZCS SDK arrives (docs/HARDWARE-Z108.md).
        services.AddSingleton<KeyboardWedgeScanner>();
        services.AddSingleton<IBarcodeScannerService>(sp => sp.GetRequiredService<KeyboardWedgeScanner>());
        services.AddSingleton<IReceiptPrinterService, LoggingNoOpPrinter>();

        // UI
        services.AddSingleton<AppShell>();
        services.AddTransient<StartupViewModel>();
        services.AddTransient<StartupPage>();
        services.AddTransient<FirstRunViewModel>();
        services.AddTransient<FirstRunPage>();
        services.AddTransient<HomeViewModel>();
        services.AddTransient<HomePage>();

        return builder.Build();
    }

    private static void LoadConfiguration(ConfigurationManager configuration)
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in new[] { "appsettings.json", "appsettings.local.json" })
        {
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is not null)
            {
                // AddJsonStream reads eagerly, so disposing the stream afterwards is fine.
                configuration.AddJsonStream(stream);
            }
        }
    }
}
