using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("users");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Username).HasMaxLength(32).IsRequired();
        b.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
        b.Property(x => x.PinHash).HasMaxLength(512);
        b.Property(x => x.PasswordHash).HasMaxLength(512);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.IsLocked);
        b.Ignore(x => x.IsActive);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TenantId, x.Username }).IsUnique();

        b.OwnsMany(x => x.Branches, o =>
        {
            o.ToTable("user_branches");
            o.WithOwner().HasForeignKey("UserId");
            o.Property(x => x.BranchId);
            o.HasKey("UserId", nameof(UserBranch.BranchId));
            o.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Navigation(x => x.Branches).HasField("_branches").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        b.OwnsMany(x => x.RoleAssignments, o =>
        {
            o.ToTable("user_roles");
            o.WithOwner().HasForeignKey("UserId");
            o.Property<int>("Id").ValueGeneratedOnAdd();
            o.HasKey("Id");
            o.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            o.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            o.HasIndex("UserId", nameof(UserRoleAssignment.RoleId), nameof(UserRoleAssignment.BranchId)).IsUnique();
        });
        b.Navigation(x => x.RoleAssignments).HasField("_roles").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

internal sealed class RoleConfiguration : IEntityTypeConfiguration<Role>
{
    public void Configure(EntityTypeBuilder<Role> b)
    {
        b.ToTable("roles");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Code).HasMaxLength(20).IsRequired();
        b.Property(x => x.Name).HasMaxLength(100).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.IsOwner);
        b.Ignore(x => x.PermissionKeys);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();

        b.OwnsMany(x => x.PermissionEntries, o =>
        {
            o.ToTable("role_permissions");
            o.WithOwner().HasForeignKey("RoleId");
            o.Property(x => x.PermissionKey).HasMaxLength(64);
            o.HasKey("RoleId", nameof(RolePermission.PermissionKey));
        });
        b.Navigation(x => x.PermissionEntries).HasField("_permissions").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

internal sealed class BusinessSettingConfiguration : IEntityTypeConfiguration<BusinessSettingRecord>
{
    public void Configure(EntityTypeBuilder<BusinessSettingRecord> b)
    {
        b.ToTable("business_settings");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Key).HasMaxLength(64).IsRequired();
        b.Property(x => x.Value).IsRequired();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.TenantId, x.Key, x.Version }).IsUnique();
    }
}
