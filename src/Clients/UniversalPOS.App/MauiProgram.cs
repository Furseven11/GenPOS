using SkiaSharp.Views.Maui.Controls.Hosting;
using ZXing.Net.Maui.Controls;
using System.Reflection;
using CommunityToolkit.Maui;
using Microsoft.Extensions.Configuration;
using Microsoft.Maui.LifecycleEvents;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Pages;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.App.ViewModels;
using UniversalPOS.Application;
using UniversalPOS.Application.Abstractions.Devices;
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
            .UseMauiCommunityToolkit()
            .UseBarcodeReader()
            .UseSkiaSharp()
            .ConfigureMauiHandlers(_ =>
            {
                SoftKeyboard.CloseForPickers();
                NoAutofill.ForAllBoxes();
            })
            .ConfigureFonts(fonts =>
            {
                // Bundled so the look is identical offline on every device (licences in Resources/Fonts/LICENSES.md).
                fonts.AddFont("Inter-Regular.ttf", "Inter");
                fonts.AddFont("Inter-Medium.ttf", "InterMedium");
                fonts.AddFont("Inter-SemiBold.ttf", "InterSemiBold");
                fonts.AddFont("Inter-Bold.ttf", "InterBold");
                fonts.AddFont("Inter-ExtraBold.ttf", "InterExtraBold");
                fonts.AddFont("MaterialSymbolsRounded.ttf", "Icons");
            })
            .ConfigureLifecycleEvents(ConfigureInactivityHooks);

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
            PhotosDirectory = Path.Combine(FileSystem.AppDataDirectory, "photos"),
            BackupWorkDirectory = Path.Combine(FileSystem.CacheDirectory, "backup-work"),
        });

        // PIN/password hashing (PBKDF2) and device-signature support.
        services.AddUniversalPosSecurity();

        // Cloud API: reachability, device enrolment and tokens (Sprint 02).
        var apiBase = builder.Configuration["ApiBaseUrl"];
        services.AddUniversalPosCloudClient(Uri.TryCreate(apiBase, UriKind.Absolute, out var uri) ? uri : null, AppInfo.Current.VersionString);

        // App updates: manifest on the update server, installers verified by SHA-256 (docs/DEVELOPMENT.md §6c).
        var manifestUrl = builder.Configuration["UpdateManifestUrl"];
        services.AddUniversalPosUpdates(new UniversalPOS.Application.Updates.UpdateFeedOptions
        {
            ManifestUrl = Uri.TryCreate(manifestUrl, UriKind.Absolute, out var manifest) ? manifest : null,
#if DEBUG
            AllowHttp = true,
#endif
            DownloadFolder = Path.Combine(FileSystem.CacheDirectory, "updates"),
        });
#if ANDROID
        services.AddSingleton<UniversalPOS.App.Services.Updates.IUpdateInstaller, UniversalPOS.App.Platforms.AndroidUpdateInstaller>();
#elif WINDOWS
        services.AddSingleton<UniversalPOS.App.Services.Updates.IUpdateInstaller, UniversalPOS.App.Platforms.WindowsUpdateInstaller>();
#endif
        services.AddSingleton<UniversalPOS.App.Services.Updates.UpdateCenter>();
        services.AddSingleton<UniversalPOS.App.Services.Sync.SyncCenter>();

        // Device cloud identity: key in the platform keystore, refresh token in SecureStorage.
#if ANDROID
        services.AddSingleton<IDeviceKeyStore, UniversalPOS.App.Platforms.AndroidKeystoreDeviceKeyStore>();
        services.AddSingleton<IFingerprintVault, UniversalPOS.App.Platforms.AndroidFingerprintVault>();
#elif WINDOWS
        services.AddSingleton<IDeviceKeyStore, UniversalPOS.App.Platforms.WindowsCngDeviceKeyStore>();
#endif
        services.AddSingleton<IDeviceCredentialVault, SecureStorageDeviceCredentialVault>();
        services.AddSingleton<IHardwareIdentity, HardwareIdentity>();

        // Hardware: generic implementations until the ZCS SDK arrives (docs/HARDWARE-Z108.md).
        services.AddSingleton<KeyboardWedgeScanner>();
        services.AddSingleton<IBarcodeScannerService>(sp => sp.GetRequiredService<KeyboardWedgeScanner>());
        services.AddSingleton<IPrinterSettingsStore, PreferencesPrinterSettingsStore>();
        services.AddSingleton<IReceiptPrinterService, ConfigurablePrinter>();
        services.AddSingleton<IKitchenPrinterStore, PreferencesKitchenPrinterStore>();
        services.AddSingleton<IKitchenPrinter, KitchenPrinter>();
#if ANDROID
        services.AddSingleton<IBluetoothPrinterLink, UniversalPOS.App.Platforms.AndroidBluetoothPrinterLink>();
        services.AddSingleton<IPcPrinterLink, UnsupportedPcPrinterLink>();
#elif WINDOWS
        services.AddSingleton<IBluetoothPrinterLink, UniversalPOS.App.Platforms.WindowsBluetoothPrinterLink>();
        services.AddSingleton<IPcPrinterLink, UniversalPOS.App.Platforms.WindowsPcPrinterLink>();
#else
        services.AddSingleton<IBluetoothPrinterLink, UnsupportedBluetoothPrinterLink>();
        services.AddSingleton<IPcPrinterLink, UnsupportedPcPrinterLink>();
#endif
        services.AddSingleton<IProductPhotoStore, ProductPhotoStore>();
        services.AddSingleton<ICameraScanner, CameraScanner>();

        // Backup files: the device's backup folder and the daily automatic backup (docs/SPRINT-09.md).
        services.AddSingleton<BackupFolder>();
        services.AddSingleton<AutoBackupService>();

        // Self-ordering kiosks (docs/SPRINT-19.md): the till's server, and this device's own side when it is a kiosk.
        services.AddUniversalPosSelfOrdering(new UniversalPOS.Infrastructure.SelfOrdering.SelfOrderServerOptions(
            int.Parse(AppEdition.SelfOrderPort, System.Globalization.CultureInfo.InvariantCulture), Path.Combine(FileSystem.AppDataDirectory, "photos")));

        // UI services
        services.AddSingleton<INavigator, ShellNavigator>();
        services.AddSingleton<INotifier, Notifier>();
        services.AddSingleton<UniversalPOS.App.ViewModels.IAutoSignInSettings, UniversalPOS.App.ViewModels.PreferencesAutoSignInSettings>();
        services.AddSingleton<ICounterHardwareSettings, CounterHardwareSettings>();
        services.AddSingleton<IUiDispatcher, MainThreadDispatcher>();
        services.AddSingleton<IAppEnvironment, MauiAppEnvironment>();
        services.AddSingleton<IApprovalPrompt, ApprovalPrompt>();
        services.AddSingleton<IFileExchange, MauiFileExchange>();
        services.AddSingleton<SessionScreens>();
        services.AddSingleton<ISessionScreens>(sp => sp.GetRequiredService<SessionScreens>());
        services.AddSingleton<InactivityMonitor>();
        services.AddSingleton(UniversalPOS.App.Services.StartupCrashLog.Problems);
        services.AddSingleton<CommandRunner>();
        services.AddSingleton<AppChrome>();

        // Screens
        services.AddSingleton<AppShell>();
        services.AddTransient<StartupPage>();
        services.AddSingleton<StartupViewModel>(); // one: the loading screen shows what Transfer, Reset and Restore are doing too
        AddScreen<FirstRunPage, FirstRunViewModel>(services);
#if BETA
        services.AddTransient<UniversalPOS.App.Beta.SampleStoreViewModel>();
#endif
        AddScreen<FirstUserPage, FirstUserViewModel>(services);
        AddScreen<JoinAccountPage, JoinAccountViewModel>(services);
        AddScreen<KioskPage, KioskViewModel>(services);
        AddScreen<KioskSetupPage, KioskSetupViewModel>(services);
        AddScreen<SelfOrderSetupPage, SelfOrderSetupViewModel>(services);
        AddScreen<SignInPage, SignInViewModel>(services);
        AddScreen<LockPage, LockViewModel>(services);
        AddScreen<ApprovalPage, ApprovalViewModel>(services);
        AddScreen<HomePage, HomeViewModel>(services);
        services.AddTransient<SettingsPage>();
        AddScreen<UsersPage, UsersViewModel>(services);
        AddScreen<LockedUsersPage, LockedUsersViewModel>(services);
        AddScreen<UserEditPage, UserEditViewModel>(services);
        AddScreen<RolesPage, RolesViewModel>(services);
        AddScreen<RoleEditPage, RoleEditViewModel>(services);
        AddScreen<BusinessPage, BusinessViewModel>(services);
        AddScreen<SecuritySettingsPage, SecuritySettingsViewModel>(services);
        AddScreen<LastPiecePage, LastPieceViewModel>(services);
        AddScreen<AuditLogPage, AuditLogViewModel>(services);
        AddScreen<CloudAccountPage, CloudAccountViewModel>(services);
        AddScreen<DeviceTransferPage, DeviceTransferViewModel>(services);
        AddScreen<SyncPage, SyncViewModel>(services);
        AddScreen<ChangeCredentialsPage, ChangeCredentialsViewModel>(services);
        AddScreen<ProductsPage, ProductsViewModel>(services);
        AddScreen<ProductEditPage, ProductEditViewModel>(services);
        AddScreen<CatalogSetupPage, CatalogSetupViewModel>(services);
        AddScreen<CatalogCsvPage, CatalogCsvViewModel>(services);
        AddScreen<PriceCheckPage, PriceCheckViewModel>(services);
        AddScreen<CategoriesPage, CategoriesViewModel>(services);
        AddScreen<ServiceMovePage, ServiceMoveViewModel>(services);
        AddScreen<StockPage, StockViewModel>(services);
        AddScreen<StockItemPage, StockItemViewModel>(services);
        AddScreen<StockDocumentsPage, StockDocumentsViewModel>(services);
        AddScreen<TransfersPage, TransfersViewModel>(services);
        AddScreen<TransferPage, TransferViewModel>(services);
        AddScreen<SerialsPage, SerialsViewModel>(services);
        AddScreen<JobsPage, JobsViewModel>(services);
        AddScreen<JobPage, JobViewModel>(services);
        AddScreen<QuotationsPage, QuotationsViewModel>(services);
        AddScreen<QuotationPage, QuotationViewModel>(services);
        AddScreen<ReservationsPage, ReservationsViewModel>(services);
        AddScreen<ReservationPage, ReservationViewModel>(services);
        AddScreen<InstallmentsPage, InstallmentsViewModel>(services);
        AddScreen<GadgetSettingsPage, GadgetSettingsViewModel>(services);
        AddScreen<StockDocumentPage, StockDocumentViewModel>(services);
        AddScreen<StockCountPage, StockCountViewModel>(services);
        AddScreen<OpenSackPage, OpenSackViewModel>(services);
        AddScreen<TillPage, TillViewModel>(services);
        AddScreen<FastOrderPage, TillViewModel>(services);
        services.AddTransient<StoreOrderPage>();
        services.AddTransient<StoreOrderViewModel>();
        AddScreen<StoreOrdersPage, StoreOrdersViewModel>(services);
        AddScreen<ReadyListPage, ReadyListViewModel>(services);
        AddScreen<FastSetupPage, FastSetupViewModel>(services);
        AddScreen<MenuBoardPage, MenuBoardViewModel>(services);
        AddScreen<MealsPage, MealsViewModel>(services);
        AddScreen<ItemSizesPage, ItemSizesViewModel>(services);
        AddScreen<RecipesPage, RecipesViewModel>(services);
        AddScreen<RecipeEditPage, RecipeEditViewModel>(services);
        AddScreen<SalesPage, SalesViewModel>(services);
        AddScreen<SaleDetailsPage, SaleDetailsViewModel>(services);
        AddScreen<PrinterSettingsPage, PrinterSettingsViewModel>(services);
        AddScreen<CustomersPage, CustomersViewModel>(services);
        AddScreen<CustomerPage, CustomerViewModel>(services);
        AddScreen<CustomerEditPage, CustomerEditViewModel>(services);
        AddScreen<SaleReturnPage, SaleReturnViewModel>(services);
        AddScreen<BirRegistrationPage, BirRegistrationViewModel>(services);
        AddScreen<RecordsPage, RecordsViewModel>(services);
        AddScreen<CashDrawerPage, CashDrawerViewModel>(services);
        AddScreen<ReadingsPage, ReadingsViewModel>(services);
        AddScreen<SuppliersPage, SuppliersViewModel>(services);
        AddScreen<SupplierPage, SupplierViewModel>(services);
        AddScreen<SupplierEditPage, SupplierEditViewModel>(services);
        AddScreen<PurchaseOrdersPage, PurchaseOrdersViewModel>(services);
        AddScreen<PurchaseOrderPage, PurchaseOrderViewModel>(services);
        AddScreen<ExpensesPage, ExpensesViewModel>(services);
        AddScreen<DashboardPage, DashboardViewModel>(services);
        AddScreen<ReportsPage, ReportsViewModel>(services);
        AddScreen<InventoryValuePage, InventoryValueViewModel>(services);
        AddScreen<DeliveryReportPage, DeliveryReportViewModel>(services);
        AddScreen<DeliveryPage, DeliveryViewModel>(services);
        AddScreen<ServicesPage, ServicesViewModel>(services);
        AddScreen<ServiceWalletsPage, ServiceWalletsViewModel>(services);
        AddScreen<TodaysMenuPage, TodaysMenuViewModel>(services);
        AddScreen<FoodSettingsPage, FoodSettingsViewModel>(services);
        AddScreen<ManagePage, ManageViewModel>(services);
        AddScreen<WholeBusinessPage, WholeBusinessViewModel>(services);
        AddScreen<ServiceToolPage, ServiceToolViewModel>(services);
        AddScreen<StoreModulesPage, StoreModulesViewModel>(services);
        AddScreen<BackupPage, BackupViewModel>(services);

        return builder.Build();
    }

    private static void AddScreen<TPage, TViewModel>(IServiceCollection services)
        where TPage : class
        where TViewModel : class
    {
        services.AddTransient<TPage>();
        services.AddTransient<TViewModel>();
    }

    /// <summary>Every touch or key press resets the auto-lock timer (Android hooks are in MainActivity).</summary>
    private static void ConfigureInactivityHooks(ILifecycleBuilder events)
    {
#if WINDOWS
        events.AddWindows(windows => windows
            .OnWindowCreated(window => UniversalPOS.App.Platforms.StartCover.Put(window, () => HookInput(window)))
            .OnActivated((window, _) => HookInput(window)));
#else
        _ = events;
#endif
    }

#if WINDOWS
    private static void HookInput(Microsoft.UI.Xaml.Window window)
    {
        if (UniversalPOS.App.Platforms.StartCover.IsAlone
            || window.Content is not Microsoft.UI.Xaml.FrameworkElement root || root.Tag is "upos-input-hooked")
        {
            return;
        }

        root.Tag = "upos-input-hooked";
        var monitor = IPlatformApplication.Current?.Services.GetService<InactivityMonitor>();
        if (monitor is null)
        {
            return;
        }

        root.AddHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => monitor.Touch()), handledEventsToo: true);
        root.AddHandler(Microsoft.UI.Xaml.UIElement.KeyDownEvent,
            new Microsoft.UI.Xaml.Input.KeyEventHandler((_, _) => monitor.Touch()), handledEventsToo: true);
    }
#endif

    private static void LoadConfiguration(ConfigurationManager configuration)
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in new[] { "appsettings.json", "appsettings.beta.json", "appsettings.local.json" })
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
