namespace UniversalPOS.Infrastructure.Postgres.Persistence.Records;

// Sprint 10 Step 3: master data the server hands out to every device of the business (sync pull).

/// <summary>
/// The server's copy of one master-data record (<c>sync.master_records</c>): the full payload in the devices' own shape,
/// its version, and a sequence number from <c>sync.master_seq</c> that grows with every change, so a device asks for
/// "everything after N".
/// </summary>
public sealed class CloudMasterRecord
{
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = null!;
    public Guid Id { get; set; }

    /// <summary>For a price, the product it belongs to (so the portal can find a product's prices).</summary>
    public Guid? ParentId { get; set; }

    public long RowVersion { get; set; }
    public string Payload { get; set; } = null!;
    public long Seq { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>"device" or "portal".</summary>
    public string Origin { get; set; } = null!;
    public Guid? OriginDeviceId { get; set; }
    public Guid? OriginUserId { get; set; }
}

/// <summary>
/// A device's change that lost against the server's newer version (<c>sync.master_conflicts</c>, append-only). The
/// server kept its own version; the device's payload is kept here so the owner can see what was overruled.
/// </summary>
public sealed class CloudMasterConflictRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = null!;
    public Guid RecordId { get; set; }
    public Guid DeviceId { get; set; }
    public long DeviceVersion { get; set; }
    public long ServerVersion { get; set; }
    public string DevicePayload { get; set; } = null!;
    public DateTimeOffset At { get; set; }
}

/// <summary>
/// The append-only log of stock transfers between stores (<c>sync.transfer_events</c>, Sprint 13): one row when the goods
/// leave and one for each receipt, settlement or cancellation. Each store downloads only the rows of its own transfers.
/// </summary>
public sealed class CloudTransferEventRecord
{
    public long Seq { get; set; }
    public Guid TenantId { get; set; }

    /// <summary>The transfer's id for "transfer_sent", otherwise the entry's id.</summary>
    public Guid Id { get; set; }
    public Guid TransferId { get; set; }
    public Guid FromBranchId { get; set; }
    public Guid ToBranchId { get; set; }
    public string Kind { get; set; } = null!;
    public string? EntryType { get; set; }
    public Guid DeviceId { get; set; }
    public string Payload { get; set; } = null!;
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}
