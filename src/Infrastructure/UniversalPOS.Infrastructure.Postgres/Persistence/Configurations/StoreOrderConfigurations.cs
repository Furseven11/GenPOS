using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Domain.StoreOrders;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Persistence.Configurations;

internal sealed class StoreOrderBranchConfiguration : IEntityTypeConfiguration<StoreOrderBranchRecord>
{
    public void Configure(EntityTypeBuilder<StoreOrderBranchRecord> b)
    {
        b.ToTable("order_branches", CloudDbContext.SyncSchema);
        b.HasKey(x => new { x.TenantId, x.BranchId });
        b.Property(x => x.Phone).HasMaxLength(StoreOrderSettings.MaxPhoneLength);
        b.Property(x => x.Email).HasMaxLength(StoreOrderSettings.MaxEmailLength);
    }
}

internal sealed class StoreOrderPosterConfiguration : IEntityTypeConfiguration<StoreOrderPosterRecord>
{
    public void Configure(EntityTypeBuilder<StoreOrderPosterRecord> b)
    {
        b.ToTable("order_posters", CloudDbContext.SyncSchema);
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(40).IsRequired();
        b.Property(x => x.Code).HasMaxLength(OrderLinkCode.Length).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.BranchId });
    }
}

internal sealed class StoreOrderLinkConfiguration : IEntityTypeConfiguration<StoreOrderLinkRecord>
{
    public void Configure(EntityTypeBuilder<StoreOrderLinkRecord> b)
    {
        b.ToTable("order_links", CloudDbContext.SyncSchema);
        b.HasKey(x => x.Hash);
        b.Property(x => x.Hash).HasMaxLength(64);
        b.HasIndex(x => new { x.TenantId, x.PosterId, x.CreatedAt });
    }
}

internal sealed class StoreOrderHoldConfiguration : IEntityTypeConfiguration<StoreOrderHoldRecord>
{
    public void Configure(EntityTypeBuilder<StoreOrderHoldRecord> b)
    {
        b.ToTable("order_holds", CloudDbContext.SyncSchema);
        b.HasKey(x => new { x.TenantId, x.BranchId, x.DeviceId, x.OrderId, x.ProductId, x.Area });
    }
}
