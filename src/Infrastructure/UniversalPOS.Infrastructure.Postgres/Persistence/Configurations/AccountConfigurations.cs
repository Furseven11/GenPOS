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
        b.Property(x => x.ClientNumber).HasDefaultValueSql("nextval('platform.client_numbers')");
        b.HasIndex(x => x.ClientNumber).IsUnique();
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

internal sealed class CloudSupportVisitConfiguration : IEntityTypeConfiguration<CloudSupportVisitRecord>
{
    public void Configure(EntityTypeBuilder<CloudSupportVisitRecord> b)
    {
        b.ToTable("support_visits", CloudDbContext.PlatformSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Reason).HasMaxLength(300).IsRequired();
        b.Property(x => x.RequestedBy).HasMaxLength(120).IsRequired();
        b.Property(x => x.EndedBy).HasMaxLength(10);
        b.HasIndex(x => x.TenantId).IsUnique().HasFilter("ended_at IS NULL").HasDatabaseName("ux_support_visits_one_at_a_time");
        b.HasIndex(x => new { x.TenantId, x.RequestedAt });
        b.HasOne<Domain.Organization.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CloudStoppedFeatureConfiguration : IEntityTypeConfiguration<CloudStoppedFeatureRecord>
{
    public void Configure(EntityTypeBuilder<CloudStoppedFeatureRecord> b)
    {
        b.ToTable("stopped_features", CloudDbContext.PlatformSchema);
        b.HasKey(x => x.Module);
        b.Property(x => x.Module).HasMaxLength(20);
    }
}

internal sealed class CloudServerErrorConfiguration : IEntityTypeConfiguration<CloudServerErrorRecord>
{
    public void Configure(EntityTypeBuilder<CloudServerErrorRecord> b)
    {
        b.ToTable("server_errors", CloudDbContext.PlatformSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Source).HasMaxLength(10).IsRequired();
        b.Property(x => x.Place).HasMaxLength(120).IsRequired();
        b.Property(x => x.Kind).HasMaxLength(80).IsRequired();
        b.HasIndex(x => new { x.Day, x.Source, x.TenantId, x.Place, x.Kind }).IsUnique().AreNullsDistinct(false).HasDatabaseName("ux_server_errors_one_a_day");
    }
}
