namespace UniversalPOS.Infrastructure.Postgres.Persistence.Records;

/// <summary>Row of <c>sync.sync_inbox</c>: every event a device pushed, unique by <see cref="EventId"/>.</summary>
public sealed class CloudInboxRecord
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public Guid? TenantId { get; set; }
    public Guid SourceDeviceId { get; set; }
    public Guid? BatchId { get; set; }
    public string EventType { get; set; } = null!;
    public string AggregateType { get; set; } = null!;
    public Guid AggregateId { get; set; }
    public int SchemaVersion { get; set; }
    public string Payload { get; set; } = null!;
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public string ProcessingStatus { get; set; } = "pending";
    public DateTimeOffset? ProcessedAt { get; set; }
    public string? Error { get; set; }
}
