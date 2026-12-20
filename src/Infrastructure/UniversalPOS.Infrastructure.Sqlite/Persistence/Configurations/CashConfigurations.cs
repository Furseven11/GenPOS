using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>Shifts; the count lines are owned rows of the shift.</summary>
internal sealed class CashSessionConfiguration : IEntityTypeConfiguration<CashSession>
{
    public void Configure(EntityTypeBuilder<CashSession> b)
    {
        b.ToTable("cash_sessions");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(10);
        b.Property(x => x.OverShortReason).HasMaxLength(200);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.IsOpen);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.Number }).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.Status });

        // At most one open shift per terminal.
        b.HasIndex(x => x.DeviceId).IsUnique().HasFilter("status = 'Open'").HasDatabaseName("IX_cash_sessions_one_open_per_device");
        b.OwnsMany(x => x.Counts, o =>
        {
            o.ToTable("cash_count_lines");
            o.WithOwner().HasForeignKey("SessionId");
            o.HasKey("SessionId", nameof(CashSessionCount.Denomination));
        });
        b.Navigation(x => x.Counts).HasField("_counts").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

/// <summary>Append-only drawer movements.</summary>
internal sealed class CashMovementConfiguration : IEntityTypeConfiguration<CashMovement>
{
    public void Configure(EntityTypeBuilder<CashMovement> b)
    {
        b.ToTable("cash_movements");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.DocumentNumber).HasMaxLength(40).IsRequired();
        b.Property(x => x.MethodCode).HasMaxLength(20).IsRequired();
        b.Property(x => x.MethodName).HasMaxLength(50).IsRequired();
        b.Property(x => x.Note).HasMaxLength(200);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CashSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.SessionId);
        b.HasIndex(x => new { x.Kind, x.DocumentId });
        b.HasIndex(x => new { x.BranchId, x.Reason, x.OccurredAt });
    }
}

/// <summary>Stored X- and Z-readings (immutable).</summary>
internal sealed class ReadingConfiguration : IEntityTypeConfiguration<Reading>
{
    public void Configure(EntityTypeBuilder<Reading> b)
    {
        b.ToTable("readings");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Type).HasConversion<string>().HasMaxLength(2);
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.TotalsJson).IsRequired();
        b.Property(x => x.Text).IsRequired();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.Type, x.Number }).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.ZCounter }).IsUnique().HasFilter("z_counter IS NOT NULL");
        b.HasIndex(x => new { x.DeviceId, x.CreatedAt });
        b.HasIndex(x => x.SessionId);
    }
}
