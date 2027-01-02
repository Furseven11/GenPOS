using UniversalPOS.Application.Abstractions.Devices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.Application;

public static class DependencyInjection
{
    /// <summary>Use cases that run on the device (MAUI app).</summary>
    public static IServiceCollection AddUniversalPosApplication(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IIdGenerator, GuidV7Generator>();
        services.AddScoped<CreateLocalBusinessHandler>();
        services.AddScoped<GetCurrentBusinessHandler>();

        // Identity and access control (docs/SPRINT-02.md)
        services.TryAddSingleton<ICurrentSession, CurrentSession>();
        services.TryAddSingleton<IApprovalStore, InMemoryApprovalStore>();
        services.AddScoped<DeviceContextReader>();
        services.AddScoped<DeviceAccessState>();
        services.TryAddSingleton<Licensing.LicenceCache>();
        services.AddScoped<Licensing.LicenceGate>();
        services.AddScoped<Licensing.StoreModulesHandler>();
        services.AddScoped<Licensing.LicenceStatusHandler>();
        services.AddScoped<PermissionResolver>();
        services.AddScoped<IAuthorizationService, AuthorizationService>();
        services.AddScoped<ApprovalService>();
        services.AddScoped<SignInHandler>();
        services.TryAddSingleton<IFingerprintVault, NoFingerprintVault>();
        services.AddScoped<FingerprintHandler>();
        services.AddScoped<CurrentUserProfileHandler>();
        services.AddScoped<IdentitySeeder>();
        services.AddScoped<FirstUserHandler>();
        services.AddScoped<JoinedOwnerHandler>();
        services.AddScoped<UserManagementHandler>();
        services.AddScoped<RoleManagementHandler>();
        services.AddScoped<BusinessAdministrationHandler>();
        services.AddScoped<SecuritySettingsHandler>();
        services.AddScoped<AuditLogViewer>();

        // Product catalog (docs/SPRINT-03.md)
        services.AddScoped<CatalogSeeder>();
        services.AddScoped<StartupUpgradeHandler>();
        services.AddScoped<CatalogSetupHandler>();
        services.AddScoped<BusinessAreas>();
        services.AddScoped<ItemCategories>();
        services.AddScoped<ProductLookup>();
        services.AddScoped<ProductManagementHandler>();
        services.AddScoped<PriceManagementHandler>();
        services.AddScoped<CatalogCsvHandler>();

        // Backup, restore and transfer (docs/SPRINT-09.md)
        services.AddScoped<Backup.BackupHandler>();
        services.AddScoped<Backup.PostRestoreHandler>();

        // Inventory (docs/SPRINT-04.md)
        services.AddScoped<InventoryHandler>();
        services.AddScoped<ExpiryBook>();
        services.AddScoped<ExpiryHandler>();
        services.AddScoped<CartPricer>();
        services.AddScoped<TillService>();
        services.AddScoped<CheckoutHandler>();
        services.AddScoped<SalesQueries>();
        services.AddScoped<ProductSalesSetupHandler>();
        services.AddScoped<InventoryQueries>();
        services.AddScoped<StockCsvImporter>();
        services.AddScoped<StockTransferHandler>();
        services.AddScoped<StockTransferQueries>();
        services.AddScoped<Customers.CustomerLedgerService>();
        services.AddScoped<Customers.CustomerHandler>();
        services.AddScoped<Customers.CustomerPaymentHandler>();
        services.AddScoped<Customers.CustomerCsvImporter>();

        // BIR controls (docs/SPRINT-06.md)
        services.AddScoped<Compliance.ComplianceService>();
        services.AddScoped<Compliance.SpecialDiscountResolver>();
        services.AddScoped<Compliance.BirRegistrationHandler>();
        services.AddScoped<Compliance.HandwrittenDocumentHandler>();
        services.AddScoped<Cash.ReadingBreakdownBuilder>();
        services.AddScoped<Compliance.ComplianceSettingsHandler>();
        services.AddScoped<Compliance.EJournalHandler>();
        services.AddScoped<Compliance.DiscountRegisterHandler>();
        services.AddScoped<ReturnHandler>();
        services.AddScoped<Cash.CashDrawer>();
        services.AddScoped<Cash.CashSupport>();
        services.AddScoped<Cash.ShiftHandler>();
        services.AddScoped<Cash.ReadingHandler>();

        // Suppliers, purchases, expenses and reports (docs/SPRINT-08.md)
        services.AddScoped<Purchasing.SupplierLedgerService>();
        services.AddScoped<Purchasing.SupplierHandler>();
        services.AddScoped<Purchasing.PurchasingPoster>();
        services.AddScoped<Purchasing.PurchaseOrderHandler>();
        services.AddScoped<Expenses.ExpenseHandler>();
        services.AddScoped<Reports.ReportsHandler>();
        services.AddScoped<Reports.DeliveryReportHandler>();
        services.AddScoped<Reports.FoodReports>();
        services.AddScoped<Reports.BirReportsHandler>();

        // E-wallet, load and bills services (docs/SPRINT-08d.md)
        services.AddScoped<EServices.ServiceHandler>();
        services.AddScoped<Food.FoodHandler>();
        services.AddScoped<Food.OpenOrderHandler>();
        services.AddScoped<Food.FastFoodHandler>();
        services.TryAddSingleton<Food.SelfOrdering.KioskPairing>();
        services.TryAddSingleton<Food.SelfOrdering.SelfOrderPace>();
        services.TryAddSingleton<Food.SelfOrdering.SelfOrderSignal>();
        services.AddScoped<Food.SelfOrdering.SelfOrderHandler>();
        services.AddScoped<Food.SelfOrdering.SelfOrderDesk>();
        services.TryAddSingleton<Food.SelfOrdering.KioskPinGuard>();
        services.AddScoped<Food.SelfOrdering.KioskSetupHandler>();
        services.AddScoped<Food.RecipeHandler>();

        // QR advance orders of the Store (docs/SPRINT-48.md)
        services.TryAddSingleton<StoreOrders.StoreOrderSignal>();
        services.AddScoped<StoreOrders.StoreHolds>();
        services.AddScoped<StoreOrders.StoreOrderCatalog>();
        services.AddScoped<StoreOrders.IStoreOrderCounter, StoreOrders.StoreOrderHandler>();
        services.AddScoped<StoreOrders.StoreOrderDesk>();

        // Computers and gadgets (docs/SPRINT-14.md)
        services.AddScoped<Gadgets.SerialLedger>();
        services.AddScoped<Gadgets.GadgetSales>();
        services.AddScoped<Gadgets.GadgetSupport>();
        services.AddScoped<Gadgets.GadgetSettingsHandler>();
        services.AddScoped<Gadgets.SerialHandler>();
        services.AddScoped<Gadgets.QuotationHandler>();
        services.AddScoped<Gadgets.JobHandler>();
        services.AddScoped<Gadgets.ReservationHandler>();
        services.AddScoped<Gadgets.InstallmentHandler>();
        services.AddScoped<Gadgets.GadgetApplier>();
        services.AddScoped<Reports.GadgetReports>();

        // Header search over screens, settings and records
        services.AddScoped<Search.AppSearchHandler>();

        // Cloud link (device side). The host registers ICloudDeviceApi, IDeviceKeyStore and IDeviceCredentialVault.
        services.TryAddSingleton<IHardwareIdentity, NoHardwareIdentity>();
        services.TryAddSingleton<DeviceTokenProvider>();
        services.AddScoped<DeviceCloudLinkHandler>();
        services.AddScoped<LeaveDeviceHandler>();

        // Upload to the cloud (Sprint 10). The host registers ICloudSyncApi; the outbox side is in the SQLite layer.
        services.AddScoped<StockTransferApplier>();
        services.AddScoped<MasterDataApplier>();
        services.AddScoped<Devices.CounterSettingsSync>();
        services.AddScoped<SharedStockApplier>();
        services.TryAddSingleton<StockSyncState>();
        services.TryAddSingleton<OutboxSignal>();
        services.TryAddSingleton<LiveSync>();
        services.TryAddSingleton<PictureSync>();
        services.AddScoped<StockFreshnessHandler>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<Sales.LastPieceDesk>();
        services.AddScoped<Sales.LastPieceCheck>();
        services.AddScoped<LastPieceSettingsHandler>();
        services.TryAddSingleton<SyncPushService>();
        services.TryAddSingleton<UniversalPOS.Application.Abstractions.Sync.ISyncService>(sp => sp.GetRequiredService<SyncPushService>());
        services.AddScoped<SyncStatusHandler>();
        services.AddScoped<ContinueOldCounterHandler>();
        return services;
    }

    /// <summary>Use cases that run only on the Cloud API.</summary>
    public static IServiceCollection AddUniversalPosServerApplication(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IIdGenerator, GuidV7Generator>();
        services.AddScoped<ReceivePushBatchHandler>();
        services.AddScoped<ReceiveDeviceLogHandler>();
        services.AddScoped<PictureSyncHandler>();
        services.TryAddSingleton<StoreChangeSignal>();
        services.AddScoped<SyncInboxProcessor>();
        services.AddScoped<PullMasterHandler>();
        services.AddScoped<TransferSyncHandler>();
        services.AddScoped<GadgetSyncHandler>();
        services.AddScoped<ContinueCounterHandler>();
        services.AddScoped<CreateActivationCodeHandler>();
        services.AddScoped<EnrolDeviceHandler>();
        services.AddScoped<Licensing.DeviceLicenceIssuer>();
        services.AddScoped<DeviceTokenIssuer>();
        services.AddScoped<RefreshDeviceTokenHandler>();
        services.AddScoped<MoveDeviceHandler>();
        services.AddScoped<CheckDeviceCodeHandler>();
        services.AddScoped<LeaveAccountHandler>();
        services.AddScoped<RevokeDeviceHandler>();
        services.AddScoped<RecordDeviceVersionHandler>();
        return services;
    }

    /// <summary>Owner portal (Sprint 10 Step 2): read side plus device block and join codes; no device-facing handlers.</summary>
    public static IServiceCollection AddUniversalPosPortalApplication(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IIdGenerator, GuidV7Generator>();
        services.AddScoped<CreateActivationCodeHandler>();
        services.AddScoped<RevokeDeviceHandler>();
        services.AddScoped<Portal.PortalDashboardHandler>();
        services.AddScoped<Portal.PortalDevicesHandler>();
        services.AddScoped<Portal.PortalDeviceLogHandler>();
        services.AddScoped<Portal.PortalModulesHandler>();
        services.AddScoped<Portal.PortalReportsHandler>();
        services.AddScoped<Portal.PortalInventoryHandler>();
        services.AddScoped<Portal.PortalDeliveriesHandler>();
        services.AddScoped<Portal.PortalProfitHandler>();
        services.AddScoped<Portal.PortalMonthlyExportHandler>();
        services.AddScoped<Portal.PortalItemFilters>();
        services.AddScoped<Portal.PortalCatalogHandler>();
        services.AddScoped<Portal.PortalNewProductHandler>();
        services.AddScoped<Portal.PortalPictureHandler>();
        services.AddScoped<Portal.PortalContactsHandler>();
        services.AddScoped<Portal.PortalGroupsHandler>();
        services.AddScoped<Portal.PortalDeletionHandler>();
        services.AddScoped<Portal.PortalBranchHandler>();
        services.AddScoped<Portal.PortalPayablesHandler>();
        services.AddScoped<Portal.PortalStockHandler>();
        services.AddScoped<Portal.PortalExpiryHandler>();
        services.AddScoped<Portal.PortalSalesHandler>();
        services.AddScoped<Portal.PortalTransferHandler>();
        services.AddScoped<Portal.PortalSerialHandler>();
        services.AddScoped<Portal.PortalDraftHandler>();
        services.AddScoped<Portal.PortalServiceSetupHandler>();
        services.AddScoped<Portal.PortalCounterSettingsHandler>();
        services.AddScoped<Portal.PortalStoreOrdersHandler>();
        services.AddScoped<Portal.PortalPeopleHandler>();
        return services;
    }

    /// <summary>Provider portal (Sprint 16).</summary>
    public static IServiceCollection AddUniversalPosProviderApplication(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IIdGenerator, GuidV7Generator>();
        services.AddScoped<Provider.ProviderClientsHandler>();
        return services;
    }
}
