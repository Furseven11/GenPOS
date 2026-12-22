using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Configurations;

internal sealed class CloudPlanConfiguration : IEntityTypeConfiguration<CloudPlanRecord>
{
    public void Configure(EntityTypeBuilder<CloudPlanRecord> b)
    {
        b.ToTable("plans", CloudDbContext.PlatformSchema);
        b.HasKey(x => x.Code);
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(60).IsRequired();
    }
}

internal sealed class CloudAccountConfiguration : IEntityTypeConfiguration<CloudAccountRecord>
{
    public void Configure(EntityTypeBuilder<CloudAccountRecord> b)
    {
        // tenant_id's foreign key is deferred and added in the migration: account and business are joined in one transaction.
        b.ToTable("accounts", CloudDbContext.PlatformSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.PlanCode).HasMaxLength(20).IsRequired();
        b.Property(x => x.Status).HasMaxLength(16).IsRequired();
        b.Property(x => x.OwnerEmail).HasMaxLength(256);
        b.HasIndex(x => x.TenantId).IsUnique();
        b.HasIndex(x => x.OwnerEmail).IsUnique();
        b.HasOne<CloudPlanRecord>().WithMany().HasForeignKey(x => x.PlanCode).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CloudTrialDeviceConfiguration : IEntityTypeConfiguration<CloudTrialDeviceRecord>
{
    public void Configure(EntityTypeBuilder<CloudTrialDeviceRecord> b)
    {
        b.ToTable("trial_devices", CloudDbContext.PlatformSchema);
        b.HasKey(x => x.HardwareHash);
        b.Property(x => x.HardwareHash).HasMaxLength(64);
        b.HasOne<CloudAccountRecord>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CloudAccountModuleConfiguration : IEntityTypeConfiguration<CloudAccountModuleRecord>
{
    public void Configure(EntityTypeBuilder<CloudAccountModuleRecord> b)
    {
        b.ToTable("account_modules", CloudDbContext.PlatformSchema);
        b.HasKey(x => new { x.AccountId, x.Module });
        b.Property(x => x.Module).HasMaxLength(20);
        b.HasOne<CloudAccountRecord>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CloudStoreModuleConfiguration : IEntityTypeConfiguration<CloudStoreModuleRecord>
{
    public void Configure(EntityTypeBuilder<CloudStoreModuleRecord> b)
    {
        b.ToTable("store_modules", CloudDbContext.PlatformSchema);
        b.HasKey(x => new { x.TenantId, x.BranchId, x.Module });
        b.Property(x => x.Module).HasMaxLength(20);
        b.HasOne<Domain.Organization.Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
    }
}
