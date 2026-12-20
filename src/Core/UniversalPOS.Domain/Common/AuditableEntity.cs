namespace UniversalPOS.Domain.Common;

/// <summary>Entity with creation/update metadata. Timestamps are always UTC.</summary>
public abstract class AuditableEntity : Entity
{
    protected AuditableEntity(Guid id, DateTimeOffset createdAt, Guid? createdBy) : base(id)
    {
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        CreatedBy = createdBy;
        UpdatedAt = CreatedAt;
    }

    protected AuditableEntity() { }

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Master-data version; increments on every change. Used for server-wins conflict detection.</summary>
    public long RowVersion { get; private set; } = 1;

    protected void Touch(DateTimeOffset now)
    {
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }
}
