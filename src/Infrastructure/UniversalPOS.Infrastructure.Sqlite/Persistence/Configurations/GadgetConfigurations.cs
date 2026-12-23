using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>
/// Computers and gadgets (docs/SPRINT-14.md). Like stock transfers, no foreign keys to products, sales or customers: records
/// of the store's other devices are shown from their own snapshots, also when the product or sale is not on this device.
/// </summary>
internal static class GadgetColumns
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Agreed lines are written and read as a whole with their document, so they are one JSON column.</summary>
    public static PropertyBuilder<IReadOnlyList<AgreedLine>> AsJson(this PropertyBuilder<IReadOnlyList<AgreedLine>> p) =>
        p.HasConversion(
            new ValueConverter<IReadOnlyList<AgreedLine>, string>(v => JsonSerializer.Serialize(v, Json), v => JsonSerializer.Deserialize<List<AgreedLine>>(v, Json)!),
            new ValueComparer<IReadOnlyList<AgreedLine>>((a, b) => ReferenceEquals(a, b), v => v.Count, v => v));
}

internal sealed class SerialUnitConfiguration : IEntityTypeConfiguration<SerialUnit>
{
    public void Configure(EntityTypeBuilder<SerialUnit> b)
    {
        b.ToTable("serial_units");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Sku).HasMaxLength(60);
        b.Property(x => x.ProductName).HasMaxLength(200);
        b.Property(x => x.Serial).HasMaxLength(UnitSerial.MaxLength).IsRequired();
        b.Property(x => x.Serial2).HasMaxLength(UnitSerial.MaxLength);
        b.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.SupplierName).HasMaxLength(120);
        b.Property(x => x.SaleNumber).HasMaxLength(40);
        b.Property(x => x.CustomerName).HasMaxLength(120);
        b.Property(x => x.WarrantyBy).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.UnitSerial);
        b.Ignore(x => x.Warranty);
        b.Ignore(x => x.CanBeSold);
        b.HasIndex(x => new { x.BranchId, x.Serial });
        b.HasIndex(x => new { x.BranchId, x.Serial2 }).HasFilter("serial2 IS NOT NULL");
        b.HasIndex(x => new { x.BranchId, x.State, x.ProductId });
        b.HasIndex(x => x.SaleId);

        // Append-only: everything that happened to the unit.
        b.OwnsMany(x => x.Entries, o =>
        {
            o.ToTable("serial_entries");
            o.WithOwner().HasForeignKey("UnitId");
            o.HasKey(x => x.Id);
            o.Property(x => x.Id).ValueGeneratedNever();
            o.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.UserName).HasMaxLength(100);
            o.Property(x => x.DocumentNumber).HasMaxLength(40);
            o.Property(x => x.Party).HasMaxLength(120);
            o.Property(x => x.Note).HasMaxLength(300);
            o.Property(x => x.WarrantyBy).HasConversion<string>().HasMaxLength(20);
            o.HasIndex("UnitId");
        });
        b.Navigation(x => x.Entries).HasField("_entries").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

internal sealed class QuotationConfiguration : IEntityTypeConfiguration<Quotation>
{
    public void Configure(EntityTypeBuilder<Quotation> b)
    {
        b.ToTable("quotations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Title).HasMaxLength(100).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CustomerName).HasMaxLength(100);
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Notes).HasMaxLength(500);
        b.Property(x => x.PreparedBy).HasMaxLength(100);
        b.Property(x => x.SaleNumber).HasMaxLength(40);
        b.Property(x => x.Lines).AsJson().HasColumnName("lines_json");
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.Total);
        b.HasIndex(x => new { x.TenantId, x.IsPackage, x.Status, x.UpdatedAt });
        b.HasIndex(x => x.SaleId);
    }
}

internal sealed class JobOrderConfiguration : IEntityTypeConfiguration<JobOrder>
{
    public void Configure(EntityTypeBuilder<JobOrder> b)
    {
        b.ToTable("job_orders");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CustomerName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.ItemName).HasMaxLength(200).IsRequired();
        b.Property(x => x.Serial).HasMaxLength((UnitSerial.MaxLength * 2) + 1);
        b.Property(x => x.NewSerial).HasMaxLength((UnitSerial.MaxLength * 2) + 1);
        b.Property(x => x.Problem).HasMaxLength(500).IsRequired();
        b.Property(x => x.Accessories).HasMaxLength(300);
        b.Property(x => x.SaleNumber).HasMaxLength(40);
        b.Property(x => x.BillNumber).HasMaxLength(40);
        b.Property(x => x.SentTo).HasMaxLength(120);
        b.Property(x => x.WarrantyBy).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Lines).AsJson().HasColumnName("lines_json");
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.Total);
        b.Ignore(x => x.IsOpen);
        b.Ignore(x => x.Warranty);
        b.HasIndex(x => new { x.BranchId, x.Status, x.OpenedAt });
        b.HasIndex(x => x.BillId);
        b.OwnsMany(x => x.Entries, o =>
        {
            o.ToTable("job_order_entries");
            o.WithOwner().HasForeignKey("JobOrderId");
            o.HasKey(x => x.Id);
            o.Property(x => x.Id).ValueGeneratedNever();
            o.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.UserName).HasMaxLength(100);
            o.Property(x => x.Note).HasMaxLength(500);
            o.Property(x => x.Party).HasMaxLength(120);
            o.Property(x => x.SaleNumber).HasMaxLength(40);
            o.Property(x => x.NewSerial).HasMaxLength((UnitSerial.MaxLength * 2) + 1);
            o.Property(x => x.Lines).AsJson().HasColumnName("lines_json");
            o.HasIndex("JobOrderId");
        });
        b.Navigation(x => x.Entries).HasField("_entries").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> b)
    {
        b.ToTable("reservations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Number).HasMaxLength(40).IsRequired();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CustomerName).HasMaxLength(100).IsRequired();
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Rule).HasMaxLength(500);
        b.Property(x => x.Notes).HasMaxLength(300);
        b.Property(x => x.SaleNumber).HasMaxLength(40);
        b.Property(x => x.Lines).AsJson().HasColumnName("lines_json");
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.Total);
        b.Ignore(x => x.ToPay);
        b.Ignore(x => x.HoldsStock);
        b.HasIndex(x => new { x.BranchId, x.Status, x.CreatedAt });
        b.HasIndex(x => x.SaleId);
        b.OwnsMany(x => x.Entries, o =>
        {
            o.ToTable("reservation_entries");
            o.WithOwner().HasForeignKey("ReservationId");
            o.HasKey(x => x.Id);
            o.Property(x => x.Id).ValueGeneratedNever();
            o.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.UserName).HasMaxLength(100);
            o.Property(x => x.MethodCode).HasMaxLength(20);
            o.Property(x => x.MethodName).HasMaxLength(50);
            o.Property(x => x.Reference).HasMaxLength(60);
            o.Property(x => x.Number).HasMaxLength(40);
            o.Property(x => x.Note).HasMaxLength(300);
            o.HasIndex("ReservationId");
        });
        b.Navigation(x => x.Entries).HasField("_entries").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}

internal sealed class InstallmentConfiguration : IEntityTypeConfiguration<Installment>
{
    public void Configure(EntityTypeBuilder<Installment> b)
    {
        b.ToTable("installments");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.SaleNumber).HasMaxLength(40).IsRequired();
        b.Property(x => x.Lender).HasMaxLength(60).IsRequired();
        b.Property(x => x.ApprovalCode).HasMaxLength(40).IsRequired();
        b.Property(x => x.CustomerName).HasMaxLength(100);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.HasIndex(x => new { x.BranchId, x.Balance });
        b.HasIndex(x => x.SaleId);
        b.OwnsMany(x => x.Entries, o =>
        {
            o.ToTable("installment_entries");
            o.WithOwner().HasForeignKey("InstallmentId");
            o.HasKey(x => x.Id);
            o.Property(x => x.Id).ValueGeneratedNever();
            o.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.UserName).HasMaxLength(100);
            o.Property(x => x.Reference).HasMaxLength(60);
            o.Property(x => x.Note).HasMaxLength(300);
            o.HasIndex("InstallmentId");
        });
        b.Navigation(x => x.Entries).HasField("_entries").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}
