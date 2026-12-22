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

    /// <summary>
    /// Sync download (Sprint 10 Step 3): the record now matches the server's copy at <paramref name="rowVersion"/>, which is
    /// higher than this device's (server wins). Only the sync applier calls the entities' ApplyRemote methods that use this.
    /// </summary>
    protected void AdoptRemoteVersion(long rowVersion, DateTimeOffset updatedAt)
    {
        if (rowVersion < 1)
        {
            throw new DomainException("A synced record needs a version.");
        }

        RowVersion = rowVersion;
        UpdatedAt = Guard.Utc(updatedAt, nameof(updatedAt));
    }

    protected void Touch(DateTimeOffset now)
    {
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }
}
