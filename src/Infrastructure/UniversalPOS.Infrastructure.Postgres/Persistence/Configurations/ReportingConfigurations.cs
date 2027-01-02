using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Configurations;

// Sprint 10 Step 2 part B: portal reporting tables. Ids come from the devices (UUID v7); every query filters by
// tenant_id first, so each table is indexed by tenant (and store and time where the portal reads by period).

internal sealed class CloudSalePaymentConfiguration : IEntityTypeConfiguration<CloudSalePaymentRecord>
{
    public void Configure(EntityTypeBuilder<CloudSalePaymentRecord> b)
    {
        b.ToTable("sale_payments", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.SaleId, x.LineNumber });
        b.Property(x => x.MethodCode).HasMaxLength(30).IsRequired();
        b.Property(x => x.MethodName).HasMaxLength(60).IsRequired();
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.OccurredAt });
    }
}

internal sealed class CloudSaleLineConfiguration : IEntityTypeConfiguration<CloudSaleLineRecord>
{
    public void Configure(EntityTypeBuilder<CloudSaleLineRecord> b)
    {
        b.ToTable("sale_lines", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.SaleId, x.LineNumber });
        b.Property(x => x.Sku).HasMaxLength(40).IsRequired();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
    }
}

internal sealed class CloudSaleReturnLineConfiguration : IEntityTypeConfiguration<CloudSaleReturnLineRecord>
{
    public void Configure(EntityTypeBuilder<CloudSaleReturnLineRecord> b)
    {
        b.ToTable("sale_return_lines", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.ReturnId, x.LineNumber });
        b.Property(x => x.Sku).HasMaxLength(40).IsRequired();
    }
}

internal sealed class CloudSaleReturnConfiguration : IEntityTypeConfiguration<CloudSaleReturnRecord>
{
    public void Configure(EntityTypeBuilder<CloudSaleReturnRecord> b)
    {
        b.ToTable("sale_returns", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.SeriesNumber).HasMaxLength(40);
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.OccurredAt });
    }
}

internal sealed class CloudStockMovementConfiguration : IEntityTypeConfiguration<CloudStockMovementRecord>
{
    public void Configure(EntityTypeBuilder<CloudStockMovementRecord> b)
    {
        b.ToTable("stock_movements", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasMaxLength(30).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(30);
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.ProductId });
        b.HasIndex(x => new { x.TenantId, x.DocumentId }).HasFilter("document_id IS NOT NULL"); // the items of a delivery (docs/SPRINT-54.md)
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.Seq }).IsUnique();
    }
}

internal sealed class CloudStockBalanceConfiguration : IEntityTypeConfiguration<CloudStockBalanceRecord>
{
    public void Configure(EntityTypeBuilder<CloudStockBalanceRecord> b)
    {
        b.ToTable("stock_balances", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.BranchId, x.ProductId, x.Area });
    }
}

internal sealed class CloudStoreServicesConfiguration : IEntityTypeConfiguration<CloudStoreServicesRecord>
{
    public void Configure(EntityTypeBuilder<CloudStoreServicesRecord> b)
    {
        b.ToTable("store_services", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.BranchId });
    }
}

internal sealed class CloudPortalStockDocumentConfiguration : IEntityTypeConfiguration<CloudPortalStockDocumentRecord>
{
    public void Configure(EntityTypeBuilder<CloudPortalStockDocumentRecord> b)
    {
        b.ToTable("portal_stock_documents", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(20).IsRequired();
        b.Property(x => x.Type).HasMaxLength(20).IsRequired();
        b.Property(x => x.Supplier).HasMaxLength(100);
        b.Property(x => x.Reference).HasMaxLength(60);
        b.Property(x => x.Reason).HasMaxLength(30);
        b.Property(x => x.Notes).HasMaxLength(300);
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.Number }).IsUnique();
        b.HasIndex(x => x.ReversalOfId).IsUnique();
        b.Property(x => x.LineRemarks).HasColumnType("jsonb");
    }
}

internal sealed class CloudDeliveryDraftConfiguration : IEntityTypeConfiguration<CloudDeliveryDraftRecord>
{
    public void Configure(EntityTypeBuilder<CloudDeliveryDraftRecord> b)
    {
        b.ToTable("delivery_drafts", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.Content).HasColumnType("jsonb").IsRequired();
    }
}

internal sealed class CloudStockHoldConfiguration : IEntityTypeConfiguration<CloudStockHoldRecord>
{
    public void Configure(EntityTypeBuilder<CloudStockHoldRecord> b)
    {
        b.ToTable("stock_holds", CloudDbContext.SyncSchema);
        b.HasKey(x => new { x.TenantId, x.BranchId, x.DeviceId, x.ProductId, x.Area, x.MovementId });
    }
}

internal sealed class CloudStockRulesConfiguration : IEntityTypeConfiguration<CloudStockRulesRecord>
{
    public void Configure(EntityTypeBuilder<CloudStockRulesRecord> b)
    {
        b.ToTable("stock_rules", CloudDbContext.SyncSchema);
        b.HasKey(x => new { x.TenantId, x.BranchId });
        b.Property(x => x.ExpiryDays).HasDefaultValue(30);
    }
}

internal sealed class CloudStockExpiryConfiguration : IEntityTypeConfiguration<CloudStockExpiryRecord>
{
    public void Configure(EntityTypeBuilder<CloudStockExpiryRecord> b)
    {
        b.ToTable("stock_expiries", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.Seq }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.ExpiresOn });
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.ProductId });
    }
}

internal sealed class CloudDeliveryConfiguration : IEntityTypeConfiguration<CloudDeliveryRecord>
{
    public void Configure(EntityTypeBuilder<CloudDeliveryRecord> b)
    {
        b.ToTable("deliveries", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.Supplier).HasMaxLength(120);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.Seq }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.ReceivedAt });
    }
}

internal sealed class CloudStockLevelConfiguration : IEntityTypeConfiguration<CloudStockLevelRecord>
{
    public void Configure(EntityTypeBuilder<CloudStockLevelRecord> b)
    {
        b.ToTable("stock_levels", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.BranchId, x.ProductId, x.Area });
    }
}

internal sealed class CloudProductConfiguration : IEntityTypeConfiguration<CloudProductRecord>
{
    public void Configure(EntityTypeBuilder<CloudProductRecord> b)
    {
        b.ToTable("products", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Sku).HasMaxLength(40).IsRequired();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Type).HasMaxLength(20).IsRequired();
        b.HasQueryFilter(x => x.DeletedAt == null); // a deleted one is in no list; its history asks for it with IgnoreQueryFilters
        b.HasIndex(x => new { x.TenantId, x.Sku });
    }
}

internal sealed class CloudUnitConfiguration : IEntityTypeConfiguration<CloudUnitRecord>
{
    public void Configure(EntityTypeBuilder<CloudUnitRecord> b)
    {
        b.ToTable("units", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).HasMaxLength(20).IsRequired();
        b.Property(x => x.Name).HasMaxLength(60).IsRequired();
        b.HasIndex(x => x.TenantId);
    }
}

internal sealed class CloudCategoryConfiguration : IEntityTypeConfiguration<CloudCategoryRecord>
{
    public void Configure(EntityTypeBuilder<CloudCategoryRecord> b)
    {
        b.ToTable("categories", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.HasQueryFilter(x => x.DeletedAt == null); // a deleted one is in no list; its history asks for it with IgnoreQueryFilters
        b.HasIndex(x => x.TenantId);
    }
}

internal sealed class CloudCustomerConfiguration : IEntityTypeConfiguration<CloudCustomerRecord>
{
    public void Configure(EntityTypeBuilder<CloudCustomerRecord> b)
    {
        b.ToTable("customers", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).HasMaxLength(20).IsRequired();
        b.Property(x => x.Name).HasMaxLength(120).IsRequired();
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Status).HasMaxLength(20).IsRequired();
        b.HasIndex(x => x.TenantId);
    }
}

internal sealed class CloudCustomerLedgerConfiguration : IEntityTypeConfiguration<CloudCustomerLedgerRecord>
{
    public void Configure(EntityTypeBuilder<CloudCustomerLedgerRecord> b)
    {
        b.ToTable("customer_ledger", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasMaxLength(30).IsRequired();
        b.Property(x => x.ReferenceNumber).HasMaxLength(40);
        b.HasIndex(x => new { x.TenantId, x.CustomerId, x.OccurredAt });
    }
}

internal sealed class CloudSupplierConfiguration : IEntityTypeConfiguration<CloudSupplierRecord>
{
    public void Configure(EntityTypeBuilder<CloudSupplierRecord> b)
    {
        b.ToTable("suppliers", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).HasMaxLength(20).IsRequired();
        b.Property(x => x.Name).HasMaxLength(120).IsRequired();
        b.Property(x => x.Status).HasMaxLength(20).IsRequired();
        b.HasIndex(x => x.TenantId);
    }
}

internal sealed class CloudSupplierLedgerConfiguration : IEntityTypeConfiguration<CloudSupplierLedgerRecord>
{
    public void Configure(EntityTypeBuilder<CloudSupplierLedgerRecord> b)
    {
        b.ToTable("supplier_ledger", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasMaxLength(30).IsRequired();
        b.Property(x => x.ReferenceNumber).HasMaxLength(40);
        b.Property(x => x.Note).HasMaxLength(200);
        b.HasIndex(x => new { x.TenantId, x.SupplierId, x.OccurredAt });
        b.HasIndex(x => x.DocumentId).HasFilter("document_id IS NOT NULL");
        // One line can be taken back once.
        b.HasIndex(x => x.ReversalOfId).IsUnique().HasFilter("reversal_of_id IS NOT NULL");
    }
}

internal sealed class CloudServiceConfiguration : IEntityTypeConfiguration<CloudServiceRecord>
{
    public void Configure(EntityTypeBuilder<CloudServiceRecord> b)
    {
        b.ToTable("services", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        b.Property(x => x.ProviderName).HasMaxLength(80).IsRequired();
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.OccurredAt });
    }
}

internal sealed class CloudExpenseConfiguration : IEntityTypeConfiguration<CloudExpenseRecord>
{
    public void Configure(EntityTypeBuilder<CloudExpenseRecord> b)
    {
        b.ToTable("expenses", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.CategoryName).HasMaxLength(80).IsRequired();
        b.Property(x => x.Description).HasMaxLength(200);
        b.Property(x => x.PaidFrom).HasMaxLength(20).IsRequired();
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.OccurredAt });
    }
}

internal sealed class CloudDeviceLogConfiguration : IEntityTypeConfiguration<CloudDeviceLogRecord>
{
    public void Configure(EntityTypeBuilder<CloudDeviceLogRecord> b)
    {
        b.ToTable("device_log", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.Action).HasMaxLength(60).IsRequired();
        b.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        b.Property(x => x.EntityType).HasMaxLength(40).IsRequired();
        b.Property(x => x.Facts).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Before).HasColumnType("jsonb");
        b.HasIndex(x => new { x.TenantId, x.OccurredAt });
        b.HasIndex(x => new { x.TenantId, x.DeviceId, x.OccurredAt });
    }
}

internal sealed class PictureHolderConfiguration : IEntityTypeConfiguration<PictureHolderRecord>
{
    public void Configure(EntityTypeBuilder<PictureHolderRecord> b)
    {
        b.ToTable("picture_holders", CloudDbContext.SyncSchema);
        b.HasKey(x => new { x.TenantId, x.ProductId, x.DeviceId });
        b.Property(x => x.Hash).HasMaxLength(64).IsRequired();
    }
}

internal sealed class CloudZReadingConfiguration : IEntityTypeConfiguration<CloudZReadingRecord>
{
    public void Configure(EntityTypeBuilder<CloudZReadingRecord> b)
    {
        b.ToTable("z_readings", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.BusinessDate });
        b.HasIndex(x => new { x.DeviceId, x.ZCounter });
    }
}

internal sealed class CloudMasterConfiguration : IEntityTypeConfiguration<CloudMasterRecord>
{
    public const string Sequence = "master_seq";

    public void Configure(EntityTypeBuilder<CloudMasterRecord> b)
    {
        b.ToTable("master_records", CloudDbContext.SyncSchema);
        b.HasKey(x => new { x.TenantId, x.Kind, x.Id });
        b.Property(x => x.Kind).HasMaxLength(20);
        b.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Seq).HasDefaultValueSql($"nextval('{CloudDbContext.SyncSchema}.{Sequence}')");
        b.Property(x => x.Origin).HasMaxLength(10);
        b.HasIndex(x => new { x.TenantId, x.Seq }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.Kind, x.ParentId });
    }
}

internal sealed class CloudMasterConflictConfiguration : IEntityTypeConfiguration<CloudMasterConflictRecord>
{
    public void Configure(EntityTypeBuilder<CloudMasterConflictRecord> b)
    {
        b.ToTable("master_conflicts", CloudDbContext.SyncSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasMaxLength(20);
        b.Property(x => x.DevicePayload).HasColumnType("jsonb").IsRequired();
        b.HasIndex(x => new { x.TenantId, x.At });
    }
}

internal sealed class CloudTransferEventConfiguration : IEntityTypeConfiguration<CloudTransferEventRecord>
{
    public void Configure(EntityTypeBuilder<CloudTransferEventRecord> b)
    {
        b.ToTable("transfer_events", CloudDbContext.SyncSchema);
        b.HasKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.Seq).UseIdentityAlwaysColumn(); // an identity column needs no extra right on a sequence
        b.Property(x => x.Kind).HasMaxLength(20);
        b.Property(x => x.EntryType).HasMaxLength(20);
        b.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
        b.HasIndex(x => new { x.TenantId, x.Seq }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.TransferId });
    }
}

internal sealed class CloudStoreEventConfiguration : IEntityTypeConfiguration<CloudStoreEventRecord>
{
    public void Configure(EntityTypeBuilder<CloudStoreEventRecord> b)
    {
        b.ToTable("store_events", CloudDbContext.SyncSchema);
        b.HasKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.Seq).UseIdentityAlwaysColumn();
        b.Property(x => x.Kind).HasMaxLength(40);
        b.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
        b.HasIndex(x => new { x.TenantId, x.Seq }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.Kind, x.AggregateId });
    }
}

internal sealed class CloudSerialEntryConfiguration : IEntityTypeConfiguration<CloudSerialEntryRecord>
{
    public void Configure(EntityTypeBuilder<CloudSerialEntryRecord> b)
    {
        b.ToTable("serial_entries", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.Serial).HasMaxLength(60).IsRequired();
        b.Property(x => x.Serial2).HasMaxLength(60);
        b.Property(x => x.Type).HasMaxLength(20).IsRequired();
        b.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
        b.HasIndex(x => new { x.TenantId, x.Serial });
        b.HasIndex(x => new { x.TenantId, x.Serial2 }).HasFilter("serial2 IS NOT NULL");
    }
}

internal sealed class CloudSaleSalespersonConfiguration : IEntityTypeConfiguration<CloudSaleSalespersonRecord>
{
    public void Configure(EntityTypeBuilder<CloudSaleSalespersonRecord> b)
    {
        b.ToTable("sale_salespeople", CloudDbContext.ReportingSchema);
        b.HasKey(x => new { x.TenantId, x.SaleId, x.UserId });
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.HasIndex(x => new { x.TenantId, x.OccurredAt });
    }
}
