namespace UniversalPOS.Infrastructure.Postgres.Persistence.Records;

/// <summary>Row of <c>sync.sync_inbox</c>: every event a device pushed, unique by <see cref="EventId"/>.</summary>
public sealed class CloudInboxRecord
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public Guid? TenantId { get; set; }

    /// <summary>The sending device's branch, from its token (Sprint 10).</summary>
    public Guid? BranchId { get; set; }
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

/// <summary>
/// Row of <c>reporting.sales</c> (Sprint 10): one completed sale as the device recorded it. Written once from the
/// device's event; only the void columns are ever set afterwards (once).
/// </summary>
public sealed class CloudSaleRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid? UserId { get; set; }
    public string Number { get; set; } = null!;
    public string? SeriesNumber { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public decimal Gross { get; set; }
    public decimal Discounts { get; set; }
    public decimal Total { get; set; }
    public decimal Vat { get; set; }
    public string? OrderType { get; set; }

    /// <summary>Only on fast food and café orders (letter and number called out to the customer).</summary>
    public string? OrderCode { get; set; }
    public int LineCount { get; set; }
    public Guid InboxEventId { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public string? VoidNumber { get; set; }

    // Step 2 part B: the rest of the sale's totals for the portal (profit, tax breakdown, carinderia).
    public decimal SpecialDiscounts { get; set; }
    public decimal VatExemptions { get; set; }
    public decimal VatableSales { get; set; }
    public decimal VatExemptSales { get; set; }
    public decimal ZeroRatedSales { get; set; }
    public decimal CostTotal { get; set; }
    public Guid? CustomerId { get; set; }
    public string? ChannelName { get; set; }
    public decimal ChannelCommission { get; set; }
    public int? GuestCount { get; set; }
}
