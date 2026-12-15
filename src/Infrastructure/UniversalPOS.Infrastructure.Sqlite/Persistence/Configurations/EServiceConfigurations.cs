using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>E-wallet, load and bills services (Sprint 08d). Immutable apart from the void fields; the account number is field-encrypted.</summary>
internal sealed class ServiceTransactionConfiguration : IEntityTypeConfiguration<ServiceTransaction>
{
    public void Configure(EntityTypeBuilder<ServiceTransaction> b)
    {
        b.ToTable("service_transactions");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ProviderCode).HasMaxLength(20).IsRequired();
        b.Property(x => x.ProviderName).HasMaxLength(50).IsRequired();
        b.Property(x => x.WalletCode).HasMaxLength(20).IsRequired();
        b.Property(x => x.AccountProtected).HasMaxLength(500);
        b.Property(x => x.AccountLast4).HasMaxLength(4);
        b.Property(x => x.CustomerName).HasMaxLength(100);
        b.Property(x => x.Reference).HasMaxLength(40);
        b.Property(x => x.FeeSeriesNumber).HasMaxLength(40);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.VoidReason).HasMaxLength(200);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.Collect);
        b.Ignore(x => x.Give);
        b.Ignore(x => x.PrincipalCash);
        b.Ignore(x => x.WalletEffect);
        b.Ignore(x => x.MaskedAccount);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServiceWallet>().WithMany().HasForeignKey(x => x.WalletId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Sale>().WithMany().HasForeignKey(x => x.FeeSaleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.Number).IsUnique();
        b.HasIndex(x => new { x.BranchId, x.OccurredAt });
        b.HasIndex(x => x.Reference);
    }
}

internal sealed class ServiceWalletConfiguration : IEntityTypeConfiguration<ServiceWallet>
{
    public void Configure(EntityTypeBuilder<ServiceWallet> b)
    {
        b.ToTable("service_wallets");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).HasMaxLength(20).IsRequired();
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.Code }).IsUnique();
    }
}

/// <summary>Append-only wallet ledger: inserted once, never updated or deleted.</summary>
internal sealed class ServiceWalletEntryConfiguration : IEntityTypeConfiguration<ServiceWalletEntry>
{
    public void Configure(EntityTypeBuilder<ServiceWalletEntry> b)
    {
        b.ToTable("service_wallet_ledger");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ReferenceType).HasMaxLength(30).IsRequired();
        b.Property(x => x.ReferenceNumber).HasMaxLength(40);
        b.Property(x => x.Reason).HasMaxLength(200);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServiceWallet>().WithMany().HasForeignKey(x => x.WalletId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.WalletId, x.OccurredAt });
        b.HasIndex(x => new { x.ReferenceType, x.ReferenceId });
    }
}
