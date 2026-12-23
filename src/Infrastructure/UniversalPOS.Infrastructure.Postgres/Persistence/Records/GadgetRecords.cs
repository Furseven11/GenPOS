namespace UniversalPOS.Infrastructure.Postgres.Persistence.Records;

/// <summary>
/// The append-only log of what the devices of a store share with each other (<c>sync.store_events</c>, Sprint 14): serial numbers,
/// quotations, jobs, reservations and installments. Each store downloads its own rows and the shared ones.
/// </summary>
public sealed class CloudStoreEventRecord
{
    public long Seq { get; set; }
    public Guid TenantId { get; set; }

    /// <summary>The uploaded event's id.</summary>
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }

    /// <summary>For every store of the business.</summary>
    public bool Shared { get; set; }
    public string Kind { get; set; } = null!;
    public Guid AggregateId { get; set; }
    public Guid DeviceId { get; set; }
    public string Payload { get; set; } = null!;
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}

/// <summary>One step in the life of a unit with a serial number (<c>reporting.serial_entries</c>, Sprint 14), for lookups in all stores.</summary>
public sealed class CloudSerialEntryRecord
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid BranchId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid ProductId { get; set; }
    public string Serial { get; set; } = null!;
    public string? Serial2 { get; set; }
    public string Type { get; set; } = null!;
    public DateTimeOffset OccurredAt { get; set; }
    public string Payload { get; set; } = null!;
}

/// <summary>What one salesperson sold on one sale (<c>reporting.sale_salespeople</c>, Sprint 14).</summary>
public sealed class CloudSaleSalespersonRecord
{
    public Guid TenantId { get; set; }
    public Guid SaleId { get; set; }
    public Guid UserId { get; set; }
    public Guid BranchId { get; set; }
    public string Name { get; set; } = null!;
    public decimal Quantity { get; set; }
    public decimal Amount { get; set; }
    public decimal Cost { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}
