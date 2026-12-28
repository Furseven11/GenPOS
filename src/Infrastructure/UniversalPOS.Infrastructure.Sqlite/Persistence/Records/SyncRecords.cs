namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

public static class OutboxStatus
{
    public const string Pending = "pending";
    public const string Sending = "sending";
    public const string Acked = "acked";
    public const string Rejected = "rejected";
}

/// <summary>Row of <c>sync_outbox</c>. Written in the same transaction as the business change.</summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public string EventType { get; set; } = null!;
    public string AggregateType { get; set; } = null!;
    public Guid AggregateId { get; set; }
    public int SchemaVersion { get; set; } = 1;
    public string Payload { get; set; } = null!;
    public DateTimeOffset OccurredAt { get; set; }
    public string SyncStatus { get; set; } = OutboxStatus.Pending;
    public int RetryCount { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? AckedAt { get; set; }

    /// <summary>After a failed upload: not before this time (Sprint 10 back-off).</summary>
    public DateTimeOffset? NextAttemptAt { get; set; }
}

public sealed class InboxRecord
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public string Stream { get; set; } = null!;
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public string Status { get; set; } = "pending";

    /// <summary>The record as downloaded, for one that waits (docs/SPRINT-20.md).</summary>
    public string? Payload { get; set; }

    /// <summary>What it waits for.</summary>
    public string? Reason { get; set; }
}

public sealed class SyncCursor
{
    public string Stream { get; set; } = null!;
    public long LastSequence { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SyncConflict
{
    public Guid Id { get; set; }
    public string EntityType { get; set; } = null!;
    public Guid EntityId { get; set; }
    public string? LocalVersion { get; set; }
    public string? CloudVersion { get; set; }
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Per-terminal document numbering (not BIR invoice series; those come in Phase 4).</summary>
public sealed class DocumentSequence
{
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid TerminalId { get; set; }
    public string DocumentType { get; set; } = null!;
    public string Prefix { get; set; } = string.Empty;
    public long NextValue { get; set; } = 1;
}

public sealed class AppSetting
{
    public string Key { get; set; } = null!;
    public string Value { get; set; } = null!;
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Row of <c>audit_logs</c>: append-only and hash-chained per device.</summary>
public sealed class AuditLogRecord
{
    public Guid Id { get; set; }
    public long Sequence { get; set; }
    public Guid? TenantId { get; set; }
    public Guid? BranchId { get; set; }
    public Guid? DeviceId { get; set; }
    public Guid? UserId { get; set; }
    public string Action { get; set; } = null!;
    public string EntityType { get; set; } = null!;
    public Guid EntityId { get; set; }
    public string? OldValues { get; set; }
    public string? NewValues { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string PrevHash { get; set; } = null!;
    public string Hash { get; set; } = null!;
}

/// <summary>One issued document in the terminal's e-journal (Sprint 06): append-only and hash-chained per device.</summary>
public sealed class EJournalRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public long Sequence { get; set; }
    public Guid? UserId { get; set; }
    public string DocumentType { get; set; } = null!;
    public Guid DocumentId { get; set; }
    public string DocumentNumber { get; set; } = null!;
    public string Text { get; set; } = null!;
    public DateTimeOffset OccurredAt { get; set; }
    public string PrevHash { get; set; } = null!;
    public string Hash { get; set; } = null!;
}
