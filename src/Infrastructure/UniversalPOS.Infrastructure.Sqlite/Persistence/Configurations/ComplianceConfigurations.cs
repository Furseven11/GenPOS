using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>Append-only and effective-dated: a change adds a row.</summary>
internal sealed class TerminalRegistrationConfiguration : IEntityTypeConfiguration<TerminalRegistration>
{
    public void Configure(EntityTypeBuilder<TerminalRegistration> b)
    {
        b.ToTable("terminal_registrations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.SellerName).HasMaxLength(120);
        b.Property(x => x.SellerAddress).HasMaxLength(200);
        b.Property(x => x.Tin).HasMaxLength(20);
        b.Property(x => x.BusinessStyle).HasMaxLength(120);
        b.Property(x => x.SupplierName).HasMaxLength(120);
        b.Property(x => x.SupplierAddress).HasMaxLength(200);
        b.Property(x => x.SupplierTin).HasMaxLength(20);
        b.Property(x => x.AccreditationNumber).HasMaxLength(60);
        b.Property(x => x.PtuNumber).HasMaxLength(60);
        b.Property(x => x.Min).HasMaxLength(40);
        b.Property(x => x.SerialNumber).HasMaxLength(60);
        b.Property(x => x.FooterText).HasMaxLength(300);
        b.Property(x => x.PercentageTax).HasDefaultValue(true).HasSentinel(true);
        b.Property(x => x.CancelledReference).HasMaxLength(100);
        b.Ignore(x => x.IsComplete);
        b.Ignore(x => x.IsCancelled);
        b.Ignore(x => x.Details);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.EffectiveFrom });
    }
}

/// <summary>One row per terminal and series type; the row version guards against two writers taking the same number.</summary>
internal sealed class DocumentSeriesConfiguration : IEntityTypeConfiguration<DocumentSeries>
{
    public void Configure(EntityTypeBuilder<DocumentSeries> b)
    {
        b.ToTable("document_series");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.Type }).IsUnique();
    }
}

/// <summary>Append-only increments of the terminal totals.</summary>
internal sealed class TerminalTotalEntryConfiguration : IEntityTypeConfiguration<TerminalTotalEntry>
{
    public void Configure(EntityTypeBuilder<TerminalTotalEntry> b)
    {
        b.ToTable("terminal_totals");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.DocumentType).HasMaxLength(20).IsRequired();
        b.Property(x => x.DocumentNumber).HasMaxLength(40).IsRequired();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.OccurredAt });
        b.HasIndex(x => new { x.DocumentType, x.DocumentId }).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.Sequence });
    }
}

internal sealed class TerminalTotalBalanceConfiguration : IEntityTypeConfiguration<TerminalTotalBalance>
{
    public void Configure(EntityTypeBuilder<TerminalTotalBalance> b)
    {
        b.ToTable("terminal_total_balances");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.DeviceId).IsUnique();
    }
}

/// <summary>ID number and TIN are stored field-encrypted (AES-GCM); the lookup is a keyed hash.</summary>
internal sealed class DiscountBeneficiaryConfiguration : IEntityTypeConfiguration<DiscountBeneficiary>
{
    public void Configure(EntityTypeBuilder<DiscountBeneficiary> b)
    {
        b.ToTable("discount_beneficiaries");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TypeCode).HasMaxLength(20).IsRequired();
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.IdNumberProtected).HasColumnName("id_number_encrypted").HasMaxLength(500).IsRequired();
        b.Property(x => x.IdLookup).HasMaxLength(100).IsRequired();
        b.Property(x => x.IdLast4).HasMaxLength(4).IsRequired();
        b.Property(x => x.TinProtected).HasColumnName("tin_encrypted").HasMaxLength(500);
        b.Property(x => x.ChildNameProtected).HasColumnName("child_name_encrypted").HasMaxLength(500);
        b.Property(x => x.ChildBirthProtected).HasColumnName("child_birth_date_encrypted").HasMaxLength(200);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.MaskedId);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Domain.Customers.Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TenantId, x.TypeCode, x.IdLookup }).IsUnique();
    }
}

/// <summary>Returns: inserted once, never changed.</summary>
internal sealed class SaleReturnConfiguration : IEntityTypeConfiguration<SaleReturn>
{
    public void Configure(EntityTypeBuilder<SaleReturn> b)
    {
        b.ToTable("sale_returns");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.SeriesNumber).HasMaxLength(20);
        b.Property(x => x.SaleNumber).HasMaxLength(40).IsRequired();
        b.Property(x => x.OriginalInvoiceNumber).HasMaxLength(20);
        b.Property(x => x.RefundMethodCode).HasMaxLength(20).IsRequired();
        b.Property(x => x.RefundMethodName).HasMaxLength(50).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(200).IsRequired();
        b.Ignore(x => x.ToAccount);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Sale>().WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.SaleId);
        b.HasIndex(x => new { x.BranchId, x.OccurredAt });
        b.HasIndex(x => x.Number).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.SeriesNumber }).IsUnique().HasFilter("series_number IS NOT NULL");

        b.OwnsMany(x => x.Lines, o =>
        {
            o.ToTable("sale_return_lines");
            o.WithOwner().HasForeignKey("SaleReturnId");
            o.HasKey("SaleReturnId", nameof(SaleReturnLine.LineNumber));
            o.Property(x => x.LineNumber).ValueGeneratedNever();
            o.Property(x => x.Sku).HasMaxLength(30).IsRequired();
            o.Property(x => x.Name).HasMaxLength(120).IsRequired();
            o.Property(x => x.UnitCode).HasMaxLength(20).IsRequired();
            o.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
            o.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
            o.HasIndex(x => x.ProductId);
        });
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

/// <summary>Handwritten invoices given in place of a wrong one from this counter: inserted once, never changed.</summary>
internal sealed class ManualInvoiceConfiguration : IEntityTypeConfiguration<ManualInvoice>
{
    public void Configure(EntityTypeBuilder<ManualInvoice> b)
    {
        b.ToTable("manual_invoices");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.SaleNumber).HasMaxLength(40).IsRequired();
        b.Property(x => x.OriginalNumber).HasMaxLength(20);
        b.Property(x => x.ManualNumber).HasMaxLength(40).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(200).IsRequired();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Sale>().WithMany().HasForeignKey(x => x.SaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.SaleId).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.ManualNumber }).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.OccurredAt });
    }
}

internal sealed class EJournalConfiguration : IEntityTypeConfiguration<EJournalRecord>
{
    public void Configure(EntityTypeBuilder<EJournalRecord> b)
    {
        b.ToTable("ejournal_entries");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.DocumentType).HasMaxLength(20).IsRequired();
        b.Property(x => x.DocumentNumber).HasMaxLength(40).IsRequired();
        b.Property(x => x.Text).IsRequired();
        b.Property(x => x.PrevHash).HasMaxLength(64).IsFixedLength().IsRequired();
        b.Property(x => x.Hash).HasMaxLength(64).IsFixedLength().IsRequired();
        b.HasIndex(x => new { x.DeviceId, x.Sequence }).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.OccurredAt });
        b.HasIndex(x => x.DocumentId);
    }
}
