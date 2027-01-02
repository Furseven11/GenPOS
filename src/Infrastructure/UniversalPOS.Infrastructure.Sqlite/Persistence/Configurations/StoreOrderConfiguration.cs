using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>QR orders of the Store (docs/SPRINT-48.md). They never leave this device.</summary>
internal sealed class StoreOrderConfiguration : IEntityTypeConfiguration<StoreOrder>
{
    public void Configure(EntityTypeBuilder<StoreOrder> b)
    {
        b.ToTable("store_orders");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Link).HasMaxLength(StoreOrder.LinkLength).IsRequired();
        b.Property(x => x.Phone).HasMaxLength(StoreOrder.PhoneMaxLength).IsRequired();
        b.Property(x => x.Poster).HasMaxLength(StoreOrderSettings.MaxPosterName).IsRequired();
        b.Property(x => x.Name).HasMaxLength(StoreOrder.NameMaxLength);
        b.Property(x => x.Mobile).HasMaxLength(StoreOrder.MobileMaxLength);
        b.Property(x => x.LinesJson).IsRequired();
        b.Ignore(x => x.Lines);
        b.Ignore(x => x.Code);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.RequestId }).IsUnique();
        b.HasIndex(x => x.Link).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.Status });
        b.HasIndex(x => new { x.DeviceId, x.PlacedAt });
    }
}
