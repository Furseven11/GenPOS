using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Configurations;

internal sealed class ActivationCodeConfiguration : IEntityTypeConfiguration<ActivationCode>
{
    public void Configure(EntityTypeBuilder<ActivationCode> b)
    {
        b.ToTable("activation_codes", CloudDbContext.IdentitySchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.CodeHash).HasMaxLength(128).IsRequired();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.Note).HasMaxLength(200);
        b.HasIndex(x => x.CodeHash).IsUnique();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DeviceCredentialConfiguration : IEntityTypeConfiguration<DeviceCredential>
{
    public void Configure(EntityTypeBuilder<DeviceCredential> b)
    {
        b.ToTable("device_credentials", CloudDbContext.IdentitySchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.PublicKeySpki).HasMaxLength(512).IsRequired();
        b.Property(x => x.Algorithm).HasMaxLength(16).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.RevokedReason).HasMaxLength(200);
        b.Ignore(x => x.IsActive);
        b.HasIndex(x => x.DeviceId).IsUnique();
        b.HasOne<Device>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.DeviceId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DeviceRefreshTokenConfiguration : IEntityTypeConfiguration<DeviceRefreshToken>
{
    public void Configure(EntityTypeBuilder<DeviceRefreshToken> b)
    {
        b.ToTable("device_refresh_tokens", CloudDbContext.IdentitySchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
        b.Ignore(x => x.IsSpent);
        b.HasIndex(x => x.TokenHash).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.FamilyId });
        b.HasOne<Device>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DeviceNonceConfiguration : IEntityTypeConfiguration<DeviceNonce>
{
    public void Configure(EntityTypeBuilder<DeviceNonce> b)
    {
        b.ToTable("device_nonces", CloudDbContext.IdentitySchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.NonceHash).HasMaxLength(128).IsRequired();
        b.HasIndex(x => new { x.DeviceId, x.NonceHash }).IsUnique();
        b.HasOne<Device>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Restrict);
    }
}
