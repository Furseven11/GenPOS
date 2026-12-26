using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>One row per store and menu item once it has been ticked sold out (Sprint 08e).</summary>
internal sealed class MenuAvailabilityConfiguration : IEntityTypeConfiguration<MenuAvailability>
{
    public void Configure(EntityTypeBuilder<MenuAvailability> b)
    {
        b.ToTable("menu_availability");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.ProductId }).IsUnique();
    }
}

/// <summary>Append-only history of Today's menu ticks (Sprint 08e Step 4), for the sold-out times report.</summary>
internal sealed class MenuAvailabilityChangeConfiguration : IEntityTypeConfiguration<MenuAvailabilityChange>
{
    public void Configure(EntityTypeBuilder<MenuAvailabilityChange> b)
    {
        b.ToTable("menu_availability_changes");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.BranchId, x.ChangedAt });
    }
}

/// <summary>Open orders (Sprint 08e Step 2): working documents with their lines as JSON until paid.</summary>
internal sealed class OpenOrderConfiguration : IEntityTypeConfiguration<OpenOrder>
{
    public void Configure(EntityTypeBuilder<OpenOrder> b)
    {
        b.ToTable("open_orders");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Property(x => x.Name).HasMaxLength(OpenOrder.NameMaxLength);
        b.Property(x => x.CloseReason).HasMaxLength(OpenOrder.ReasonMaxLength);
        b.Property(x => x.LinesJson).IsRequired();
        b.Property(x => x.Code).HasColumnName("order_code").HasMaxLength(OpenOrder.CodeMaxLength);
        b.Property(x => x.KitchenStatus).HasDefaultValue(KitchenStatus.None);
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.Label);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.Status });
        b.HasIndex(x => new { x.DeviceId, x.OpenedAt });
        b.HasIndex(x => new { x.BranchId, x.OpenedAt }).HasFilter("order_code IS NOT NULL");
        b.HasIndex(x => x.SaleId).IsUnique().HasFilter("sale_id IS NOT NULL");
    }
}

/// <summary>Orders from a kiosk that wait for payment (Sprint 19). Local working notes: no outbox, deleted some time after they closed.</summary>
internal sealed class SelfOrderConfiguration : IEntityTypeConfiguration<SelfOrder>
{
    public void Configure(EntityTypeBuilder<SelfOrder> b)
    {
        b.ToTable("self_orders");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(SelfOrder.NameMaxLength);
        b.Property(x => x.SourceName).HasMaxLength(SelfOrder.SourceNameMaxLength).IsRequired();
        b.Property(x => x.CartJson).IsRequired();
        b.Ignore(x => x.Code);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.RequestId }).IsUnique();
        b.HasIndex(x => new { x.DeviceId, x.Status });
        b.HasIndex(x => new { x.DeviceId, x.PlacedAt });
    }
}

/// <summary>Recipes (Sprint 12): one per menu item and size, the ingredients as JSON.</summary>
internal sealed class RecipeConfiguration : IEntityTypeConfiguration<Recipe>
{
    public void Configure(EntityTypeBuilder<Recipe> b)
    {
        b.ToTable("recipes");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Property(x => x.LinesJson).IsRequired();
        b.Ignore(x => x.Lines);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.ProductId, x.UnitId }).IsUnique();
    }
}

/// <summary>Kitchen tickets: append-only record of what was sent to or cancelled from the kitchen.</summary>
internal sealed class KitchenTicketConfiguration : IEntityTypeConfiguration<KitchenTicket>
{
    public void Configure(EntityTypeBuilder<KitchenTicket> b)
    {
        b.ToTable("kitchen_tickets");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.StationName).HasMaxLength(KitchenTicket.StationMaxLength).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(OpenOrder.ReasonMaxLength);
        b.Property(x => x.LinesJson).IsRequired();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<OpenOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DeviceId, x.CreatedAt });
        b.HasIndex(x => new { x.BranchId, x.CreatedAt });
        b.HasIndex(x => x.OrderId);
    }
}
