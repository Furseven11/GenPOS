using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Sync;
using UniversalPOS.Infrastructure.Sqlite.Audit;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;
using UniversalPOS.Infrastructure.Sqlite.Security;
using UniversalPOS.Infrastructure.Sqlite.Sync;

namespace UniversalPOS.Infrastructure.Sqlite;

public static class DependencyInjection
{
    /// <summary>
    /// Registers the encrypted local database. The host must register an <see cref="ILocalKeyStore"/>
    /// and call <see cref="DatabaseInitializer.InitializeAsync"/> once at startup before using it.
    /// </summary>
    public static IServiceCollection AddUniversalPosSqlite(this IServiceCollection services, SqliteDatabaseOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        SQLitePCL.Batteries_V2.Init();

        services.AddSingleton(options);
        services.AddSingleton<LocalConnectionStringProvider>();
        services.AddSingleton<LocalDatabaseKeyProvider>();
        services.AddSingleton<SqlitePragmaInterceptor>();

        services.AddDbContext<LocalDbContext>(Configure, ServiceLifetime.Scoped, ServiceLifetime.Singleton);
        services.AddDbContextFactory<LocalDbContext>(Configure);

        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<WriteGate>();
        services.TryAddSingleton<OutboxSignal>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<ISharedStockStore, SharedStockStore>();
        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<IBusinessProfileRepository, BusinessProfileRepository>();
        services.AddScoped<IBranchRepository, BranchRepository>();
        services.AddScoped<IDeviceRepository, DeviceRepository>();
        services.AddScoped<IAppSettingsRepository, AppSettingsRepository>();
        services.AddScoped<IOutboxWriter, OutboxWriter>();
        services.AddScoped<IOutboxQueries, OutboxQueries>();
        services.AddScoped<IOutboxSender, OutboxSender>();
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<IAuditChainVerifier, AuditChainVerifier>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<ISecuritySettingsRepository, SecuritySettingsRepository>();
        services.AddScoped<IAuditLogQueries, AuditLogQueries>();
        services.AddScoped<IUnitRepository, UnitRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IBrandRepository, BrandRepository>();
        services.AddScoped<ITaxRepository, TaxRepository>();
        services.AddScoped<ITaxSettingsRepository, TaxSettingsRepository>();
        services.AddScoped<IPriceListRepository, PriceListRepository>();
        services.AddScoped<IPriceRepository, PriceRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IUnusedRecords, UnusedRecords>();
        services.AddScoped<IStockRepository, StockRepository>();
        services.AddScoped<IDeliveryRepository, DeliveryRepository>();
        services.AddScoped<IStockExpiryRepository, StockExpiryRepository>();
        services.AddScoped<IStockDocumentRepository, StockDocumentRepository>();
        services.AddScoped<IStockTransferRepository, StockTransferRepository>();
        services.AddScoped<ISerialRepository, SerialRepository>();
        services.AddScoped<IGadgetRepository, GadgetRepository>();
        services.AddScoped<ISaleRepository, SaleRepository>();
        services.AddScoped<IHeldCartRepository, HeldCartRepository>();
        services.AddScoped<IPriceBreakRepository, PriceBreakRepository>();
        services.AddScoped<ISalesSettingsRepository, SalesSettingsRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<ICustomerLedgerRepository, CustomerLedgerRepository>();
        services.AddScoped<IDocumentNumberer, DocumentNumberer>();

        // BIR controls (docs/SPRINT-06.md)
        services.AddSingleton<Application.Abstractions.Security.IFieldProtector, FieldProtector>();
        services.AddScoped<IManualInvoiceRepository, ManualInvoiceRepository>();
        services.AddScoped<ITerminalRegistrationRepository, TerminalRegistrationRepository>();
        services.AddScoped<IDocumentSeriesRepository, DocumentSeriesRepository>();
        services.AddScoped<ITerminalTotalsRepository, TerminalTotalsRepository>();
        services.AddScoped<IDiscountBeneficiaryRepository, DiscountBeneficiaryRepository>();
        services.AddScoped<IComplianceSettingsRepository, ComplianceSettingsRepository>();
        services.AddScoped<IEJournal, EJournal>();
        services.AddScoped<ICashRepository, CashRepository>();
        services.AddScoped<IReadingRepository, ReadingRepository>();
        services.AddScoped<ICashSettingsRepository, CashSettingsRepository>();
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<ISupplierLedgerRepository, SupplierLedgerRepository>();
        services.AddScoped<IPurchaseOrderRepository, PurchaseOrderRepository>();
        services.AddScoped<IExpenseRepository, ExpenseRepository>();
        services.AddScoped<IExpenseSettingsRepository, ExpenseSettingsRepository>();
        services.AddScoped<IServiceTransactionRepository, ServiceTransactionRepository>();
        services.AddScoped<IServiceWalletRepository, ServiceWalletRepository>();
        services.AddScoped<IServiceSettingsRepository, ServiceSettingsRepository>();
        services.AddScoped<IFoodSettingsRepository, FoodSettingsRepository>();
        services.AddScoped<IBusinessSettingsStore, BusinessSettingsStore>();
        services.AddScoped<IMenuAvailabilityRepository, MenuAvailabilityRepository>();
        services.AddScoped<IOpenOrderRepository, OpenOrderRepository>();
        services.AddScoped<ISelfOrderRepository, SelfOrderRepository>();
        services.AddScoped<IStoreOrderRepository, StoreOrderRepository>();
        services.AddScoped<IRecipeRepository, RecipeRepository>();
        services.AddScoped<IKitchenTicketRepository, KitchenTicketRepository>();
        services.AddScoped<IReportQueries, ReportQueries>();

        services.AddSingleton<IProductPictureFiles, ProductPictureFiles>();

        // Backup, restore and transfer (docs/SPRINT-09.md)
        services.AddSingleton<Application.Backup.IBackupArchive, Backup.BackupArchive>();
        services.AddSingleton<Application.Backup.IRestoreState, Backup.RestoreState>();
        services.AddSingleton<Application.Devices.IFreshStart, Backup.FreshStart>();
        services.AddSingleton<Application.Backup.IBackupSecretStore, Backup.BackupSecretStore>();
        return services;

        static void Configure(IServiceProvider sp, DbContextOptionsBuilder o) =>
            o.UseSqlite(sp.GetRequiredService<LocalConnectionStringProvider>().ConnectionString)
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(sp.GetRequiredService<SqlitePragmaInterceptor>());
    }
}
