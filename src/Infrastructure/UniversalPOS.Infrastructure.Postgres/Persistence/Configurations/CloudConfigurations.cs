using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Configurations;

// Tenant safety: every tenant-owned parent has a unique (tenant_id, id) key and children reference it with
// a composite FK (tenant_id, parent_id), so a row can never point at another tenant's data.

internal sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> b)
    {
        b.ToTable("tenants", CloudDbContext.PlatformSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).HasMaxLength(20).IsRequired();
        b.Property(x => x.Name).HasMaxLength(Tenant.NameMaxLength).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasIndex(x => x.Code).IsUnique();
    }
}

internal sealed class BusinessProfileConfiguration : IEntityTypeConfiguration<BusinessProfile>
{
    public void Configure(EntityTypeBuilder<BusinessProfile> b)
    {
        b.ToTable("business_profiles", CloudDbContext.OrganizationSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasAlternateKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.LegalName).HasMaxLength(200).IsRequired();
        b.Property(x => x.TradeName).HasMaxLength(200);
        b.Property(x => x.BusinessType).HasMaxLength(100);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        b.Property(x => x.TimeZone).HasMaxLength(64).IsRequired();
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.DisplayName);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.TenantId).IsUnique();
    }
}

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> b)
    {
        b.ToTable("branches", CloudDbContext.OrganizationSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasAlternateKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.Code).HasMaxLength(20).IsRequired();
        b.Property(x => x.Name).HasMaxLength(200).IsRequired();
        b.Property(x => x.Address).HasMaxLength(500);
        b.Property(x => x.TimeZone).HasMaxLength(64).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
    }
}

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
    public void Configure(EntityTypeBuilder<Device> b)
    {
        b.ToTable("devices", CloudDbContext.IdentitySchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasAlternateKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.DeviceName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Platform).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.AppVersion).HasMaxLength(32).IsRequired();
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.BranchId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CloudInboxConfiguration : IEntityTypeConfiguration<CloudInboxRecord>
{
    public void Configure(EntityTypeBuilder<CloudInboxRecord> b)
    {
        b.ToTable("sync_inbox", CloudDbContext.SyncSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.EventType).HasMaxLength(100).IsRequired();
        b.Property(x => x.AggregateType).HasMaxLength(100).IsRequired();
        b.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
        b.Property(x => x.ProcessingStatus).HasMaxLength(16).HasDefaultValue("pending");
        b.HasIndex(x => x.EventId).IsUnique();
        b.HasIndex(x => new { x.ProcessingStatus, x.ReceivedAt });
        b.HasIndex(x => x.SourceDeviceId);
    }
}

internal sealed class CloudSaleConfiguration : IEntityTypeConfiguration<CloudSaleRecord>
{
    public void Configure(EntityTypeBuilder<CloudSaleRecord> b)
    {
        b.ToTable("sales", CloudDbContext.ReportingSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.SeriesNumber).HasMaxLength(40);
        b.Property(x => x.OrderType).HasMaxLength(20);
        b.Property(x => x.OrderCode).HasMaxLength(20);
        b.Property(x => x.VoidNumber).HasMaxLength(40);
        b.Property(x => x.ChannelName).HasMaxLength(60);
        b.HasIndex(x => new { x.TenantId, x.BranchId, x.OccurredAt });
        b.HasIndex(x => new { x.DeviceId, x.OccurredAt });
    }
}
