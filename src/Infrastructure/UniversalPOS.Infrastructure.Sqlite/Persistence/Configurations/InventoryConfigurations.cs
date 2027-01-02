using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>Append-only ledger: rows are only ever inserted.</summary>
internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> b)
    {
        b.ToTable("stock_movements");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasConversion<string>().HasMaxLength(20);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Area).HasConversion<int>();
        b.HasIndex(x => new { x.BranchId, x.ProductId, x.OccurredAt });
        b.HasIndex(x => x.DocumentId);
    }
}

/// <summary>Projection of the ledger, updated in the same transaction as each movement.</summary>
internal sealed class StockBalanceConfiguration : IEntityTypeConfiguration<StockBalance>
{
    public void Configure(EntityTypeBuilder<StockBalance> b)
    {
        b.ToTable("stock_balances");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.Status);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Area).HasConversion<int>();
        b.HasIndex(x => new { x.BranchId, x.ProductId, x.Area }).IsUnique();
    }
}

internal sealed class StockDocumentConfiguration : IEntityTypeConfiguration<StockDocument>
{
    public void Configure(EntityTypeBuilder<StockDocument> b)
    {
        b.ToTable("stock_documents");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Area).HasConversion<int>();
        b.Property(x => x.ToArea).HasConversion<int>();
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.Supplier).HasMaxLength(100);
        b.Property(x => x.Reference).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(300);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.Status, x.UpdatedAt });
        b.HasIndex(x => x.Number).IsUnique();
        b.HasOne<Domain.Purchasing.Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Purchasing.PurchaseOrder>().WithMany().HasForeignKey(x => x.PurchaseOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.Type, x.Status, x.PostedAt });

        // Lines get a local surrogate key so a draft's lines can be replaced (deleted and re-inserted) in one save.
        b.OwnsMany(x => x.Lines, o =>
        {
            o.ToTable("stock_document_lines");
            o.WithOwner().HasForeignKey("DocumentId");
            o.Property<long>("Id").ValueGeneratedOnAdd();
            o.HasKey("Id");
            o.Property(x => x.Direction).HasConversion<string>().HasMaxLength(10);
            o.Ignore(x => x.UnitCostPerBase);
            o.Property(x => x.SerialText).HasColumnName("serials");
            o.Ignore(x => x.Serials);
            o.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            o.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            o.HasIndex("DocumentId", nameof(StockDocumentLine.LineNumber));
        });
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

/// <summary>Expiration dates; only ever closed. No key to the movement or document: another counter's come separately.</summary>
internal sealed class StockExpiryConfiguration : IEntityTypeConfiguration<StockExpiry>
{
    public void Configure(EntityTypeBuilder<StockExpiry> b)
    {
        b.ToTable("stock_expiries");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Area).HasConversion<int>();
        b.Ignore(x => x.IsOpen);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.ProductId });
        b.HasIndex(x => new { x.BranchId, x.ExpiresOn });
        b.HasIndex(x => x.DocumentId);
    }
}

/// <summary>The server's copy of every delivery of the branch. No key to the document or device: most are made elsewhere.</summary>
internal sealed class BranchDeliveryConfiguration : IEntityTypeConfiguration<BranchDelivery>
{
    public void Configure(EntityTypeBuilder<BranchDelivery> b)
    {
        b.ToTable("branch_deliveries");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Area).HasConversion<int>();
        b.Property(x => x.Counter).HasMaxLength(100);
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.Supplier).HasMaxLength(120);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.ReceivedAt });
    }
}

internal sealed class CostLotConfiguration : IEntityTypeConfiguration<CostLot>
{
    public void Configure(EntityTypeBuilder<CostLot> b)
    {
        b.ToTable("cost_lots");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Supplier).HasMaxLength(100);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StockDocument>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StockMovement>().WithMany().HasForeignKey(x => x.MovementId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.ProductId, x.ReceivedAt });
    }
}
