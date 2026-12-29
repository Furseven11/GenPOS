using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

/// <summary>
/// Transfers between stores (Sprint 13). No foreign keys to products, units or stores on purpose: a transfer made elsewhere
/// is shown from its own snapshots, even before the product or the store has been downloaded. The stock movements keep theirs.
/// </summary>
internal sealed class StockTransferConfiguration : IEntityTypeConfiguration<StockTransfer>
{
    public void Configure(EntityTypeBuilder<StockTransfer> b)
    {
        b.ToTable("stock_transfers");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Problem).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Area).HasConversion<int>();
        b.Property(x => x.Number).HasMaxLength(40);
        b.Property(x => x.FromStoreName).HasMaxLength(200);
        b.Property(x => x.ToStoreName).HasMaxLength(200);
        b.Property(x => x.Notes).HasMaxLength(300);
        b.Property(x => x.SentByName).HasMaxLength(100);
        b.Property(x => x.RowVersion).IsConcurrencyToken();
        b.Ignore(x => x.ValueOpen);
        b.Ignore(x => x.ValueSent);
        b.Ignore(x => x.ValueLost);
        b.HasIndex(x => new { x.FromBranchId, x.Status });
        b.HasIndex(x => new { x.ToBranchId, x.Status });

        // Lines get a local surrogate key so a draft's lines can be replaced (deleted and re-inserted) in one save.
        b.OwnsMany(x => x.Lines, o =>
        {
            o.ToTable("stock_transfer_lines");
            o.WithOwner().HasForeignKey("TransferId");
            o.Property<long>("Id").ValueGeneratedOnAdd();
            o.HasKey("Id");
            o.Property(x => x.Sku).HasMaxLength(60);
            o.Property(x => x.ProductName).HasMaxLength(200);
            o.Property(x => x.UnitCode).HasMaxLength(20);
            o.Property(x => x.BaseUnitCode).HasMaxLength(20);
            o.Ignore(x => x.Open);
            o.Property(x => x.SerialText).HasColumnName("serials");
            o.Ignore(x => x.Serials);
            o.HasIndex("TransferId", nameof(StockTransferLine.LineNumber));
        });
        b.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();

        // Append-only: what happened after the goods left.
        b.OwnsMany(x => x.Entries, o =>
        {
            o.ToTable("stock_transfer_entries");
            o.WithOwner().HasForeignKey("TransferId");
            o.HasKey(x => x.Id);
            o.Property(x => x.Id).ValueGeneratedNever();
            o.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            o.Property(x => x.UserName).HasMaxLength(100);
            o.Property(x => x.Note).HasMaxLength(300);
            o.OwnsMany(x => x.Lines, l =>
            {
                l.ToTable("stock_transfer_entry_lines");
                l.WithOwner().HasForeignKey("EntryId");
                l.Property<long>("Id").ValueGeneratedOnAdd();
                l.HasKey("Id");
                l.Property(x => x.SerialText).HasColumnName("serials");
                l.Ignore(x => x.Serials);
                l.HasIndex("EntryId");
            });
            o.Navigation(x => x.Lines).HasField("_lines").UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        b.Navigation(x => x.Entries).HasField("_entries").UsePropertyAccessMode(PropertyAccessMode.Field).AutoInclude();
    }
}
