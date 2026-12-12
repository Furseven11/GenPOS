namespace UniversalPOS.Domain.Common;

/// <summary>
/// Base for every persisted entity. Ids are UUID v7 generated on the device
/// (<see cref="Guid.CreateVersion7()"/>), so offline devices never collide and ids sort by creation time.
/// </summary>
public abstract class Entity : IEquatable<Entity>
{
    protected Entity(Guid id)
    {
        Guard.ValidId(id, nameof(id));
        Id = id;
    }

    /// <summary>For EF Core materialisation only.</summary>
    protected Entity() { }

    public Guid Id { get; private set; }

    public bool Equals(Entity? other) =>
        other is not null && other.GetType() == GetType() && other.Id == Id;

    public override bool Equals(object? obj) => Equals(obj as Entity);

    public override int GetHashCode() => HashCode.Combine(GetType(), Id);
}
