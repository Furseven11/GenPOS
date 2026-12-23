using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Gadgets;

public enum JobKind
{
    /// <summary>A warranty claim on something this business sold.</summary>
    Claim = 1,

    /// <summary>A paid repair, also of things bought elsewhere.</summary>
    Repair = 2,
}

public enum JobStatus
{
    Received = 1,
    Checking = 2,
    AtSupplier = 3,
    Ready = 4,
    Released = 5,
    Cancelled = 6,
}

public enum JobEntryType
{
    Opened = 1,
    Checking = 2,
    SentToSupplier = 3,
    BackFromSupplier = 4,

    /// <summary>Parts and labour with their prices, replacing the earlier list.</summary>
    Estimate = 5,
    Ready = 6,

    /// <summary>The customer got another unit; the bad one stays with the store.</summary>
    Replaced = 7,
    Released = 8,
    Cancelled = 9,
    Note = 10,

    /// <summary>The sale that billed the repair was voided: the job is ready again.</summary>
    BillVoided = 11,

    /// <summary>The bad unit the store kept came back from the supplier, good or as another unit.</summary>
    UnitSettled = 12,
}

/// <summary>What came in, and from whom. Written once when the job is opened.</summary>
public sealed record JobDetails(
    JobKind Kind,
    string CustomerName,
    string? Phone,
    string ItemName,
    string? Serial,
    string Problem,
    string? Accessories,
    Guid? CustomerId = null,
    Guid? ProductId = null,
    Guid? SaleId = null,
    string? SaleNumber = null,
    DateOnly? SoldOn = null,
    DateOnly? ReplaceUntil = null,
    DateOnly? WarrantyUntil = null,
    WarrantyBy? WarrantyBy = null);

/// <summary>One step of a job. Append-only.</summary>
public sealed class JobEntry
{
    public JobEntry(Guid id, JobEntryType type, Guid deviceId, Guid userId, string? userName, DateTimeOffset occurredAt, string? note = null,
        string? party = null, Guid? approvedBy = null, Guid? saleId = null, string? saleNumber = null, string? newSerial = null,
        IEnumerable<AgreedLine>? lines = null)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        Type = Enum.IsDefined(type) ? type : throw new DomainException("Unknown job step.");
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        UserName = Guard.Optional(userName, "User", 100);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        Note = Guard.Optional(note, "Note", 500);
        Party = Guard.Optional(party, "Supplier", 120);
        ApprovedBy = approvedBy;
        SaleId = saleId;
        SaleNumber = Guard.Optional(saleNumber, "Sale number", 40);
        NewSerial = Guard.Optional(newSerial, "Serial number", UnitSerial.MaxLength * 2 + 1);
        Lines = AgreedLine.Check(lines, required: false);
        if (type == JobEntryType.SentToSupplier && Party is null)
        {
            throw new DomainException("Enter where the unit is sent.");
        }

        if (type is JobEntryType.Cancelled or JobEntryType.Note && Note is null)
        {
            throw new DomainException(type == JobEntryType.Note ? "Write the note." : "Enter why the job is cancelled.");
        }
    }

    private JobEntry() { }

    public Guid Id { get; private set; }

    public JobEntryType Type { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public string? UserName { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public string? Note { get; private set; }

    /// <summary>Where the unit was sent.</summary>
    public string? Party { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public Guid? SaleId { get; private set; }

    public string? SaleNumber { get; private set; }

    /// <summary>The serial of the unit given in place of the bad one.</summary>
    public string? NewSerial { get; private set; }

    public IReadOnlyList<AgreedLine> Lines { get; private set; } = [];
}

/// <summary>
/// A job order: a warranty claim or a repair, from the counter until the customer has the unit back (docs/SPRINT-14.md §2 and
/// §6). Its status is worked out from its steps in the order they happened, so all devices of the store agree.
/// </summary>
public sealed class JobOrder : Entity, ITenantOwned
{
    /// <summary>A warranty repair should be done within 30 days (Consumer Act, RA 7394 art. 68 and its rules).</summary>
    public const int RepairDays = 30;

    private readonly List<JobEntry> _entries = [];

    public JobOrder(Guid id, Guid tenantId, Guid branchId, Guid deviceId, string number, JobDetails details, DateTimeOffset openedAt)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(details);
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        Number = Guard.Required(number, "Job number", 40);
        Kind = Enum.IsDefined(details.Kind) ? details.Kind : throw new DomainException("Unknown kind of job.");
        CustomerId = details.CustomerId == Guid.Empty ? null : details.CustomerId;
        CustomerName = Guard.Required(details.CustomerName, "Customer name", 100);
        Phone = Guard.Optional(details.Phone, "Phone", 30);
        ProductId = details.ProductId == Guid.Empty ? null : details.ProductId;
        ItemName = Guard.Required(details.ItemName, "Item", 200);
        Serial = Guard.Optional(details.Serial, "Serial number", UnitSerial.MaxLength * 2 + 1);
        Problem = Guard.Required(details.Problem, "Problem", 500);
        Accessories = Guard.Optional(details.Accessories, "Accessories", 300);
        SaleId = details.SaleId == Guid.Empty ? null : details.SaleId;
        SaleNumber = Guard.Optional(details.SaleNumber, "Sale number", 40);
        SoldOn = details.SoldOn;
        ReplaceUntil = details.ReplaceUntil;
        WarrantyUntil = details.WarrantyUntil;
        WarrantyBy = details.WarrantyBy;
        OpenedAt = Guard.Utc(openedAt, nameof(openedAt));
        UpdatedAt = OpenedAt;
        Status = JobStatus.Received;
    }

    private JobOrder() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public string Number { get; private set; } = null!;

    public JobKind Kind { get; private set; }

    public Guid? CustomerId { get; private set; }

    public string CustomerName { get; private set; } = null!;

    public string? Phone { get; private set; }

    public Guid? ProductId { get; private set; }

    public string ItemName { get; private set; } = null!;

    public string? Serial { get; private set; }

    public string Problem { get; private set; } = null!;

    /// <summary>What came with it ("charger, bag"), so the same things go back.</summary>
    public string? Accessories { get; private set; }

    /// <summary>Claims: the sale it was bought on (also one from another store, typed from the paper receipt).</summary>
    public Guid? SaleId { get; private set; }

    public string? SaleNumber { get; private set; }

    public DateOnly? SoldOn { get; private set; }

    public DateOnly? ReplaceUntil { get; private set; }

    public DateOnly? WarrantyUntil { get; private set; }

    public WarrantyBy? WarrantyBy { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public JobStatus Status { get; private set; }

    /// <summary>Where the unit is while it is out for repair.</summary>
    public string? SentTo { get; private set; }

    /// <summary>The customer already has another unit.</summary>
    public bool IsReplaced { get; private set; }

    public string? NewSerial { get; private set; }

    /// <summary>The swapped bad unit is still the store's to settle with the supplier.</summary>
    public bool UnitOpen { get; private set; }

    /// <summary>The sale that billed the parts and labour.</summary>
    public Guid? BillId { get; private set; }

    public string? BillNumber { get; private set; }

    public DateTimeOffset? ReleasedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; } = 1;

    /// <summary>Parts and labour as last written.</summary>
    public IReadOnlyList<AgreedLine> Lines { get; private set; } = [];

    public IReadOnlyList<JobEntry> Entries => _entries;

    public decimal Total => AgreedLine.Total(Lines);

    public bool IsOpen => Status is not (JobStatus.Released or JobStatus.Cancelled);

    public WarrantyDates? Warranty => ReplaceUntil is null && WarrantyUntil is null ? null
        : new WarrantyDates(ReplaceUntil, WarrantyUntil, WarrantyBy ?? Gadgets.WarrantyBy.Store);

    /// <summary>Whole days since the unit came in.</summary>
    public int AgeInDays(DateTimeOffset now) => Math.Max(0, (int)((ReleasedAt ?? now) - OpenedAt).TotalDays);

    /// <summary>Refuses a step that makes no sense now. Entries from other devices are never refused (<see cref="Apply"/>).</summary>
    public void Check(JobEntryType type)
    {
        if (type is JobEntryType.Opened or JobEntryType.BillVoided)
        {
            throw new DomainException("This step can't be added by hand.");
        }

        if (type == JobEntryType.UnitSettled)
        {
            if (!UnitOpen)
            {
                throw new DomainException("There is no swapped unit to settle on this job.");
            }

            return;
        }

        var supplierAfterSwap = UnitOpen && type is JobEntryType.SentToSupplier or JobEntryType.Note;
        if (!IsOpen && !supplierAfterSwap && type != JobEntryType.Note)
        {
            throw new DomainException(Status == JobStatus.Cancelled ? "This job is cancelled." : "This job is finished.");
        }

        if (type == JobEntryType.Replaced && Kind != JobKind.Claim)
        {
            throw new DomainException("Only a warranty claim gets a replacement unit.");
        }

        if (type is JobEntryType.Replaced or JobEntryType.Cancelled && Status == JobStatus.AtSupplier)
        {
            throw new DomainException("The unit is at the supplier. Record it back first.");
        }

        if (type == JobEntryType.BackFromSupplier && Status != JobStatus.AtSupplier)
        {
            throw new DomainException("The unit was not sent out.");
        }

        if (type == JobEntryType.Released && Status != JobStatus.Ready)
        {
            throw new DomainException("Mark the job ready first.");
        }
    }

    /// <summary>Adds the step unless it is already here, and works the job out again.</summary>
    public bool Apply(JobEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_entries.Any(e => e.Id == entry.Id))
        {
            return false;
        }

        _entries.Add(entry);
        Recompute();
        RowVersion++;
        return true;
    }

    private void Recompute()
    {
        Status = JobStatus.Received;
        SentTo = NewSerial = BillNumber = null;
        BillId = null;
        ReleasedAt = null;
        IsReplaced = UnitOpen = false;
        Lines = [];
        foreach (var e in _entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id))
        {
            switch (e.Type)
            {
                case JobEntryType.Checking:
                    Status = JobStatus.Checking;
                    break;
                case JobEntryType.SentToSupplier:
                    SentTo = e.Party;
                    if (!IsReplaced)
                    {
                        Status = JobStatus.AtSupplier;
                    }

                    break;
                case JobEntryType.BackFromSupplier:
                    Status = JobStatus.Checking;
                    SentTo = null;
                    break;
                case JobEntryType.Estimate:
                    Lines = e.Lines;
                    break;
                case JobEntryType.Ready:
                    Status = JobStatus.Ready;
                    break;
                case JobEntryType.Replaced:
                    Status = JobStatus.Released;
                    IsReplaced = UnitOpen = true;
                    NewSerial = e.NewSerial;
                    ReleasedAt = e.OccurredAt;
                    break;
                case JobEntryType.Released:
                    Status = JobStatus.Released;
                    (BillId, BillNumber, ReleasedAt) = (e.SaleId, e.SaleNumber, e.OccurredAt);
                    break;
                case JobEntryType.BillVoided:
                    Status = JobStatus.Ready;
                    BillId = null;
                    BillNumber = null;
                    ReleasedAt = null;
                    break;
                case JobEntryType.Cancelled:
                    Status = JobStatus.Cancelled;
                    ReleasedAt = e.OccurredAt;
                    break;
                case JobEntryType.UnitSettled:
                    UnitOpen = false;
                    SentTo = null;
                    break;
            }

            UpdatedAt = e.OccurredAt;
        }
    }

    public static string StatusName(JobStatus status) => status switch
    {
        JobStatus.Received => "Received",
        JobStatus.Checking => "Checking",
        JobStatus.AtSupplier => "At the supplier",
        JobStatus.Ready => "Ready for pick-up",
        JobStatus.Released => "Released",
        _ => "Cancelled",
    };

    public static string EntryName(JobEntryType type) => type switch
    {
        JobEntryType.Opened => "Received from the customer",
        JobEntryType.Checking => "Checking",
        JobEntryType.SentToSupplier => "Sent out",
        JobEntryType.BackFromSupplier => "Back from the supplier",
        JobEntryType.Estimate => "Parts and labour",
        JobEntryType.Ready => "Ready for pick-up",
        JobEntryType.Replaced => "Replaced with another unit",
        JobEntryType.Released => "Released to the customer",
        JobEntryType.Cancelled => "Cancelled",
        JobEntryType.Note => "Note",
        JobEntryType.BillVoided => "Bill voided",
        _ => "Swapped unit settled",
    };
}
