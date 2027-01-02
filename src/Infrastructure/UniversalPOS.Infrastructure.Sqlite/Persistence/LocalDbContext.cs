using Microsoft.EntityFrameworkCore;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Converters;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence;

/// <summary>The device's operating database (SQLCipher-encrypted SQLite).</summary>
public sealed class LocalDbContext(DbContextOptions<LocalDbContext> options) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<BusinessProfile> BusinessProfiles => Set<BusinessProfile>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<OutboxMessage> SyncOutbox => Set<OutboxMessage>();
    /// <summary>Set by the outbox writer, read when the transaction is saved.</summary>
    internal bool HasNewOutboxRows { get; set; }

    public DbSet<InboxRecord> SyncInbox => Set<InboxRecord>();
    public DbSet<SyncCursor> SyncCursors => Set<SyncCursor>();
    public DbSet<SyncConflict> SyncConflicts => Set<SyncConflict>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<AuditLogRecord> AuditLogs => Set<AuditLogRecord>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<BusinessSettingRecord> BusinessSettings => Set<BusinessSettingRecord>();
    public DbSet<UnitOfMeasure> Units => Set<UnitOfMeasure>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<TaxCategory> TaxCategories => Set<TaxCategory>();
    public DbSet<TaxRate> TaxRates => Set<TaxRate>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<ProductPrice> ProductPrices => Set<ProductPrice>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<StockDocument> StockDocuments => Set<StockDocument>();
    public DbSet<CostLot> CostLots => Set<CostLot>();

    public DbSet<BranchDelivery> BranchDeliveries => Set<BranchDelivery>();
    public DbSet<StockExpiry> StockExpiries => Set<StockExpiry>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleVoid> SaleVoids => Set<SaleVoid>();
    public DbSet<HeldCart> HeldCarts => Set<HeldCart>();
    public DbSet<PriceBreak> PriceBreaks => Set<PriceBreak>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerAccount> CustomerAccounts => Set<CustomerAccount>();
    public DbSet<CustomerTransaction> CustomerTransactions => Set<CustomerTransaction>();
    public DbSet<CustomerPayment> CustomerPayments => Set<CustomerPayment>();
    public DbSet<CustomerPaymentVoid> CustomerPaymentVoids => Set<CustomerPaymentVoid>();
    public DbSet<Domain.Compliance.ManualInvoice> ManualInvoices => Set<Domain.Compliance.ManualInvoice>();

    public DbSet<Domain.Compliance.TerminalRegistration> TerminalRegistrations => Set<Domain.Compliance.TerminalRegistration>();
    public DbSet<Domain.Compliance.DocumentSeries> DocumentSeries => Set<Domain.Compliance.DocumentSeries>();
    public DbSet<Domain.Compliance.TerminalTotalEntry> TerminalTotals => Set<Domain.Compliance.TerminalTotalEntry>();
    public DbSet<Domain.Compliance.TerminalTotalBalance> TerminalTotalBalances => Set<Domain.Compliance.TerminalTotalBalance>();
    public DbSet<Domain.Compliance.DiscountBeneficiary> DiscountBeneficiaries => Set<Domain.Compliance.DiscountBeneficiary>();
    public DbSet<SaleReturn> SaleReturns => Set<SaleReturn>();
    public DbSet<EJournalRecord> EJournal => Set<EJournalRecord>();
    public DbSet<Domain.Cash.CashSession> CashSessions => Set<Domain.Cash.CashSession>();
    public DbSet<Domain.Cash.CashMovement> CashMovements => Set<Domain.Cash.CashMovement>();
    public DbSet<Domain.Cash.Reading> Readings => Set<Domain.Cash.Reading>();
    public DbSet<Domain.Purchasing.Supplier> Suppliers => Set<Domain.Purchasing.Supplier>();
    public DbSet<Domain.Purchasing.SupplierAccount> SupplierAccounts => Set<Domain.Purchasing.SupplierAccount>();
    public DbSet<Domain.Purchasing.SupplierTransaction> SupplierTransactions => Set<Domain.Purchasing.SupplierTransaction>();
    public DbSet<Domain.Purchasing.PurchaseOrder> PurchaseOrders => Set<Domain.Purchasing.PurchaseOrder>();
    public DbSet<Domain.Expenses.Expense> Expenses => Set<Domain.Expenses.Expense>();
    public DbSet<Domain.EServices.ServiceTransaction> ServiceTransactions => Set<Domain.EServices.ServiceTransaction>();
    public DbSet<Domain.EServices.ServiceWallet> ServiceWallets => Set<Domain.EServices.ServiceWallet>();
    public DbSet<Domain.EServices.ServiceWalletEntry> ServiceWalletEntries => Set<Domain.EServices.ServiceWalletEntry>();

    public DbSet<Domain.Food.MenuAvailability> MenuAvailability => Set<Domain.Food.MenuAvailability>();

    public DbSet<Domain.Food.MenuAvailabilityChange> MenuAvailabilityChanges => Set<Domain.Food.MenuAvailabilityChange>();

    public DbSet<Domain.Food.OpenOrder> OpenOrders => Set<Domain.Food.OpenOrder>();

    public DbSet<Domain.Food.SelfOrder> SelfOrders => Set<Domain.Food.SelfOrder>();

    public DbSet<Domain.StoreOrders.StoreOrder> StoreOrders => Set<Domain.StoreOrders.StoreOrder>();

    public DbSet<Domain.Food.Recipe> Recipes => Set<Domain.Food.Recipe>();

    public DbSet<Domain.Food.KitchenTicket> KitchenTickets => Set<Domain.Food.KitchenTicket>();

    public DbSet<Domain.Gadgets.SerialUnit> SerialUnits => Set<Domain.Gadgets.SerialUnit>();

    public DbSet<Domain.Gadgets.Quotation> Quotations => Set<Domain.Gadgets.Quotation>();

    public DbSet<Domain.Gadgets.JobOrder> JobOrders => Set<Domain.Gadgets.JobOrder>();

    public DbSet<Domain.Gadgets.Reservation> Reservations => Set<Domain.Gadgets.Reservation>();

    public DbSet<Domain.Gadgets.Installment> Installments => Set<Domain.Gadgets.Installment>();

    /// <summary>Shadow column sales.cost_total: the sale's cost of goods, filled in when the sale is inserted.</summary>
    internal const string SaleCostTotal = "StoredCostTotal";

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampSaleCosts();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampSaleCosts();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampSaleCosts()
    {
        foreach (var entry in ChangeTracker.Entries<Sale>().Where(e => e.State == EntityState.Added))
        {
            entry.Property(SaleCostTotal).CurrentValue = entry.Entity.CostTotal;
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<Money>().HaveConversion<MoneyToScaledLongConverter>();
        configurationBuilder.Properties<Quantity>().HaveConversion<QuantityToScaledLongConverter>();
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetToStringConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(LocalDbContext).Assembly);
    }
}
