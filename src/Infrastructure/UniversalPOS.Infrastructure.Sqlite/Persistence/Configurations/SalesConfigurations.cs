using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Converters;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>Completed sales: inserted once; only the void mark (status, void id) changes afterwards.</summary>
internal sealed class SaleConfiguration : IEntityTypeConfiguration<Sale>
{
    public void Configure(EntityTypeBuilder<Sale> b)
    {
        b.ToTable("sales");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.PriceMode).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.OrderType).HasConversion<string>().HasMaxLength(20).HasDefaultValue(OrderType.None);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CustomerName).HasMaxLength(100);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.CostTotal);

        // Sum of the lines' cost snapshots, stored once when the sale is inserted (LocalDbContext) so reports need not read the lines.
        b.Property<Domain.Common.Money>(LocalDbContext.SaleCostTotal).HasColumnName("cost_total");
        b.Ignore(x => x.ChargedAmount);
        b.Property(x => x.InvoiceNumber).HasMaxLength(20);
        b.Property(x => x.OrderCode).HasMaxLength(Domain.Food.OpenOrder.CodeMaxLength);
        b.Property(x => x.SpecialDiscountType).HasMaxLength(20);
        b.Property(x => x.BeneficiaryName).HasMaxLength(100);
        b.Property(x => x.SpecialSplit).HasConversion<string>().HasMaxLength(20).HasDefaultValue(Domain.Compliance.GroupSplit.None);
        b.Property(x => x.ChannelName).HasMaxLength(40);
        b.Property(x => x.ChannelOrderId).HasMaxLength(Sale.ChannelOrderIdMaxLength);
        b.Property(x => x.ChannelCommissionPercent).HasConversion<DecimalToScaledLongConverter>();
        b.Ignore(x => x.ServiceChargeTotal);
        b.Property(x => x.BuyerName).HasMaxLength(120);
        b.Property(x => x.BuyerAddress).HasMaxLength(200);
        b.Property(x => x.BuyerTinProtected).HasColumnName("buyer_tin_encrypted").HasMaxLength(500);
        b.Property(x => x.DiscountRecipientName).HasMaxLength(100);
        b.Property(x => x.DiscountRecipientIdProtected).HasColumnName("discount_recipient_id_encrypted").HasMaxLength(500);
        b.Property(x => x.DiscountRecipientIdLast4).HasMaxLength(4);
        b.HasOne<Domain.Compliance.DiscountBeneficiary>().WithMany().HasForeignKey(x => x.BeneficiaryId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.BeneficiaryId);
        b.HasIndex(x => new { x.DeviceId, x.InvoiceNumber }).IsUnique().HasFilter("invoice_number IS NOT NULL");
        b.HasOne<Domain.Customers.Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.CustomerId);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.OccurredAt });
        b.HasIndex(x => x.Number).IsUnique();

        b.OwnsMany(x => x.Lines, o =>
        {
            o.ToTable("sale_lines");
            o.WithOwner().HasForeignKey("SaleId");
            o.HasKey("SaleId", nameof(SaleLine.LineNumber));
            o.Property(x => x.LineNumber).ValueGeneratedNever();
            o.Property(x => x.Sku).HasMaxLength(30).IsRequired();
            o.Property(x => x.Name).HasMaxLength(120).IsRequired();
            o.Property(x => x.UnitCode).HasMaxLength(20).IsRequired();
            o.Property(x => x.PriceSource).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.TaxKind).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.TaxRate).HasConversion<DecimalToScaledLongConverter>();
            o.Property(x => x.SpecialKind).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.SpecialShare).HasConversion<DecimalToScaledLongConverter>();
            o.Property(x => x.Note).HasMaxLength(SaleLine.NoteMaxLength);
            o.Property(x => x.MealName).HasMaxLength(SaleLine.MealNameMaxLength);
            o.Property(x => x.SerialText).HasColumnName("serials");
            o.Ignore(x => x.Serials);
            o.Ignore(x => x.Bundles);
            o.Property(x => x.WarrantyBy).HasConversion<string>().HasMaxLength(20);
            o.Ignore(x => x.Warranty);
            o.Property(x => x.SalespersonName).HasMaxLength(100);
            o.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            o.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            o.HasIndex(x => x.ProductId);
        });
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        b.OwnsMany(x => x.Payments, o =>
        {
            o.ToTable("sale_payments");
            o.WithOwner().HasForeignKey("SaleId");
            o.HasKey("SaleId", nameof(SalePayment.LineNumber));
            o.Property(x => x.LineNumber).ValueGeneratedNever();
            o.Property(x => x.MethodCode).HasMaxLength(20).IsRequired();
            o.Property(x => x.MethodName).HasMaxLength(50).IsRequired();
            o.Property(x => x.Reference).HasMaxLength(120);
            o.Ignore(x => x.IsAccount);
        });
        b.Navigation(x => x.Payments).HasField("_payments").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        // Group SC/PWD bills (Sprint 08e Step 3): each beneficiary's part, for the SC/PWD sales books.
        b.OwnsMany(x => x.Beneficiaries, o =>
        {
            o.ToTable("sale_beneficiaries");
            o.WithOwner().HasForeignKey("SaleId");
            o.HasKey("SaleId", nameof(SaleBeneficiary.Position));
            o.Property(x => x.Position).ValueGeneratedNever();
            o.Property(x => x.Name).HasMaxLength(100).IsRequired();
            o.HasOne<Domain.Compliance.DiscountBeneficiary>().WithMany().HasForeignKey(x => x.BeneficiaryId).OnDelete(DeleteBehavior.Restrict);
            o.HasIndex(x => x.BeneficiaryId);
        });
        b.Navigation(x => x.Beneficiaries).HasField("_beneficiaries").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

internal sealed class SaleVoidConfiguration : IEntityTypeConfiguration<SaleVoid>
{
    public void Configure(EntityTypeBuilder<SaleVoid> b)
    {
        b.ToTable("sale_voids");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.SaleNumber).HasMaxLength(40).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(200).IsRequired();
        b.Property(x => x.SeriesNumber).HasMaxLength(20);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Sale>().WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.SeriesNumber }).IsUnique().HasFilter("series_number IS NOT NULL");
        b.HasIndex(x => x.SaleId).IsUnique();
        b.HasIndex(x => x.Number).IsUnique();
    }
}

internal sealed class HeldCartConfiguration : IEntityTypeConfiguration<HeldCart>
{
    public void Configure(EntityTypeBuilder<HeldCart> b)
    {
        b.ToTable("held_carts");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Label).HasMaxLength(100).IsRequired();
        b.Property(x => x.CartJson).IsRequired();
        b.HasIndex(x => new { x.DeviceId, x.CreatedAt });
    }
}

/// <summary>Append-only, effective-dated like product prices.</summary>
internal sealed class PriceBreakConfiguration : IEntityTypeConfiguration<PriceBreak>
{
    public void Configure(EntityTypeBuilder<PriceBreak> b)
    {
        b.ToTable("product_price_breaks");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<PriceList>().WithMany().HasForeignKey(x => x.PriceListId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ProductId, x.UnitId, x.PriceListId, x.EffectiveFrom });
    }
}
