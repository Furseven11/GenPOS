using Microsoft.EntityFrameworkCore;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Persistence;

/// <summary>Cloud database (PostgreSQL). Devices never connect to it directly; only the Cloud API does.</summary>
public sealed class CloudDbContext(DbContextOptions<CloudDbContext> options) : DbContext(options)
{
    public const string PlatformSchema = "platform";
    public const string OrganizationSchema = "organization";
    public const string IdentitySchema = "identity";
    public const string SyncSchema = "sync";
    public const string ReportingSchema = "reporting";

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<BusinessProfile> BusinessProfiles => Set<BusinessProfile>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<CloudInboxRecord> SyncInbox => Set<CloudInboxRecord>();
    public DbSet<ActivationCode> ActivationCodes => Set<ActivationCode>();
    public DbSet<DeviceCredential> DeviceCredentials => Set<DeviceCredential>();
    public DbSet<DeviceRefreshToken> DeviceRefreshTokens => Set<DeviceRefreshToken>();
    public DbSet<DeviceNonce> DeviceNonces => Set<DeviceNonce>();
    public DbSet<CloudSaleRecord> Sales => Set<CloudSaleRecord>();
    public DbSet<CloudSalePaymentRecord> SalePayments => Set<CloudSalePaymentRecord>();
    public DbSet<CloudSaleLineRecord> SaleLines => Set<CloudSaleLineRecord>();
    public DbSet<CloudSaleReturnLineRecord> SaleReturnLines => Set<CloudSaleReturnLineRecord>();
    public DbSet<CloudSaleReturnRecord> SaleReturns => Set<CloudSaleReturnRecord>();
    public DbSet<CloudStockMovementRecord> StockMovements => Set<CloudStockMovementRecord>();
    public DbSet<CloudStockBalanceRecord> StockBalances => Set<CloudStockBalanceRecord>();
    public DbSet<CloudStoreServicesRecord> StoreServices => Set<CloudStoreServicesRecord>();

    public DbSet<CloudPortalStockDocumentRecord> PortalStockDocuments => Set<CloudPortalStockDocumentRecord>();
    public DbSet<CloudDeliveryDraftRecord> DeliveryDrafts => Set<CloudDeliveryDraftRecord>();

    public DbSet<CloudDeviceLogRecord> DeviceLog => Set<CloudDeviceLogRecord>();

    public DbSet<PictureHolderRecord> PictureHolders => Set<PictureHolderRecord>();

    public DbSet<StoreOrderBranchRecord> StoreOrderBranches => Set<StoreOrderBranchRecord>();
    public DbSet<StoreOrderPosterRecord> StoreOrderPosters => Set<StoreOrderPosterRecord>();
    public DbSet<StoreOrderLinkRecord> StoreOrderLinks => Set<StoreOrderLinkRecord>();
    public DbSet<StoreOrderHoldRecord> StoreOrderHolds => Set<StoreOrderHoldRecord>();

    public DbSet<CloudStockHoldRecord> StockHolds => Set<CloudStockHoldRecord>();

    public DbSet<CloudStockRulesRecord> StockRules => Set<CloudStockRulesRecord>();
    public DbSet<CloudDeliveryRecord> Deliveries => Set<CloudDeliveryRecord>();
    public DbSet<CloudStockExpiryRecord> StockExpiries => Set<CloudStockExpiryRecord>();
    public DbSet<CloudStockLevelRecord> StockLevels => Set<CloudStockLevelRecord>();
    public DbSet<CloudProductRecord> Products => Set<CloudProductRecord>();
    public DbSet<CloudUnitRecord> Units => Set<CloudUnitRecord>();
    public DbSet<CloudCategoryRecord> Categories => Set<CloudCategoryRecord>();
    public DbSet<CloudCustomerRecord> Customers => Set<CloudCustomerRecord>();
    public DbSet<CloudCustomerLedgerRecord> CustomerLedger => Set<CloudCustomerLedgerRecord>();
    public DbSet<CloudSupplierRecord> Suppliers => Set<CloudSupplierRecord>();
    public DbSet<CloudSupplierLedgerRecord> SupplierLedger => Set<CloudSupplierLedgerRecord>();
    public DbSet<CloudServiceRecord> Services => Set<CloudServiceRecord>();
    public DbSet<CloudExpenseRecord> Expenses => Set<CloudExpenseRecord>();
    public DbSet<CloudZReadingRecord> ZReadings => Set<CloudZReadingRecord>();

    public DbSet<CloudMasterRecord> MasterRecords => Set<CloudMasterRecord>();

    public DbSet<CloudMasterConflictRecord> MasterConflicts => Set<CloudMasterConflictRecord>();

    public DbSet<CloudTransferEventRecord> TransferEvents => Set<CloudTransferEventRecord>();
    public DbSet<CloudStoreEventRecord> StoreEvents => Set<CloudStoreEventRecord>();
    public DbSet<CloudSerialEntryRecord> SerialEntries => Set<CloudSerialEntryRecord>();
    public DbSet<CloudSaleSalespersonRecord> SaleSalespeople => Set<CloudSaleSalespersonRecord>();

    public DbSet<CloudPlanRecord> Plans => Set<CloudPlanRecord>();

    public DbSet<CloudAccountRecord> Accounts => Set<CloudAccountRecord>();

    public DbSet<CloudAccountModuleRecord> AccountModules => Set<CloudAccountModuleRecord>();

    public DbSet<CloudStoreModuleRecord> StoreModules => Set<CloudStoreModuleRecord>();

    public DbSet<CloudStoppedFeatureRecord> StoppedFeatures => Set<CloudStoppedFeatureRecord>();

    public DbSet<CloudServerErrorRecord> ServerErrors => Set<CloudServerErrorRecord>();

    public DbSet<CloudSupportVisitRecord> SupportVisits => Set<CloudSupportVisitRecord>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
        configurationBuilder.Properties<Money>().HaveConversion<MoneyToDecimalConverter>().HavePrecision(19, 4);
        configurationBuilder.Properties<Quantity>().HaveConversion<QuantityToDecimalConverter>().HavePrecision(19, 4);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<int>("client_numbers", PlatformSchema);
        modelBuilder.HasSequence<long>(Configurations.CloudMasterConfiguration.Sequence, SyncSchema);
        modelBuilder.HasSequence<long>("stock_seq", SyncSchema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CloudDbContext).Assembly);
    }
}

internal sealed class MoneyToDecimalConverter()
    : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<Money, decimal>(m => m.Amount, v => new Money(v));

internal sealed class QuantityToDecimalConverter()
    : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<Quantity, decimal>(q => q.Value, v => new Quantity(v));
