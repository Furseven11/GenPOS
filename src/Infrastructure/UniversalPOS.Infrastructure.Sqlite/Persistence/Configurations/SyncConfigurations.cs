using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Configurations;

internal sealed class OutboxConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("sync_outbox");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.EventType).HasMaxLength(100).IsRequired();
        b.Property(x => x.AggregateType).HasMaxLength(100).IsRequired();
        b.Property(x => x.Payload).IsRequired();
        b.Property(x => x.SchemaVersion).HasDefaultValue(1);
        b.Property(x => x.SyncStatus).HasMaxLength(16).HasDefaultValue(OutboxStatus.Pending);
        b.Property(x => x.RetryCount).HasDefaultValue(0);
        b.HasIndex(x => x.EventId).IsUnique();
        b.HasIndex(x => new { x.SyncStatus, x.OccurredAt }).HasDatabaseName("ix_outbox_pending");
        b.Property(x => x.LastError).HasMaxLength(500);
    }
}

internal sealed class InboxConfiguration : IEntityTypeConfiguration<InboxRecord>
{
    public void Configure(EntityTypeBuilder<InboxRecord> b)
    {
        b.ToTable("sync_inbox");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Stream).HasMaxLength(100).IsRequired();
        b.Property(x => x.Status).HasMaxLength(16).HasDefaultValue("pending");
        b.Property(x => x.Reason).HasMaxLength(300);
        b.HasIndex(x => x.EventId).IsUnique();
    }
}

internal sealed class CursorConfiguration : IEntityTypeConfiguration<SyncCursor>
{
    public void Configure(EntityTypeBuilder<SyncCursor> b)
    {
        b.ToTable("sync_cursors");
        b.HasKey(x => x.Stream);
        b.Property(x => x.Stream).HasMaxLength(100);
        b.Property(x => x.LastSequence).HasDefaultValue(0L);
    }
}

internal sealed class ConflictConfiguration : IEntityTypeConfiguration<SyncConflict>
{
    public void Configure(EntityTypeBuilder<SyncConflict> b)
    {
        b.ToTable("sync_conflicts");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.EntityType).HasMaxLength(100).IsRequired();
        b.Property(x => x.Status).HasMaxLength(16).HasDefaultValue("pending");
    }
}

internal sealed class DocumentSequenceConfiguration : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> b)
    {
        b.ToTable("document_sequences");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.DocumentType).HasMaxLength(20).IsRequired();
        b.Property(x => x.Prefix).HasMaxLength(20);
        b.Property(x => x.NextValue).HasDefaultValue(1L).IsConcurrencyToken();
        b.HasIndex(x => new { x.BranchId, x.TerminalId, x.DocumentType }).IsUnique();
    }
}

internal sealed class AppSettingConfiguration : IEntityTypeConfiguration<AppSetting>
{
    public void Configure(EntityTypeBuilder<AppSetting> b)
    {
        b.ToTable("app_settings");
        b.HasKey(x => x.Key);
        b.Property(x => x.Key).HasMaxLength(100);
        b.Property(x => x.Value).IsRequired();
    }
}

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLogRecord>
{
    public void Configure(EntityTypeBuilder<AuditLogRecord> b)
    {
        b.ToTable("audit_logs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Action).HasMaxLength(100).IsRequired();
        b.Property(x => x.EntityType).HasMaxLength(100).IsRequired();
        b.Property(x => x.PrevHash).HasMaxLength(64).IsFixedLength().IsRequired();
        b.Property(x => x.Hash).HasMaxLength(64).IsFixedLength().IsRequired();
        b.HasIndex(x => x.Sequence).IsUnique();
    }
}
