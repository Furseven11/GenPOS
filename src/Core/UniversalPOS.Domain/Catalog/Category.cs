using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Catalog;

/// <summary>Product category, up to <see cref="MaxDepth"/> levels (Beverages › Soft drinks › Cola).</summary>
public sealed class Category : AuditableEntity, ITenantOwned
{
    public const int MaxDepth = 3;

    public Category(Guid id, Guid tenantId, string name, Category? parent, DateTimeOffset createdAt, Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Name = Guard.Required(name, "Category name", 100);
        SetParentCore(parent);
        IsActive = true;
    }

    private Category() { }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = null!;

    public Guid? ParentId { get; private set; }

    /// <summary>1 for a top-level category.</summary>
    public int Depth { get; private set; }

    public bool IsActive { get; private set; }

    public void Rename(string name, DateTimeOffset now)
    {
        Name = Guard.Required(name, "Category name", 100);
        Touch(now);
    }

    /// <summary>Moves the category. Only allowed when it has no sub-categories, so depths stay correct.</summary>
    public void Move(Category? parent, bool hasChildren, DateTimeOffset now)
    {
        if (hasChildren)
        {
            throw new DomainException("Move or remove the sub-categories first.");
        }

        SetParentCore(parent);
        Touch(now);
    }

    public void SetActive(bool active, DateTimeOffset now)
    {
        IsActive = active;
        Touch(now);
    }

    /// <summary>Sync download: takes the server's copy of name, parent and active.</summary>
    public void ApplyRemote(string name, Category? parent, bool isActive, long rowVersion, DateTimeOffset updatedAt)
    {
        Name = Guard.Required(name, "Category name", 100);
        SetParentCore(parent);
        IsActive = isActive;
        AdoptRemoteVersion(rowVersion, updatedAt);
    }

    private void SetParentCore(Category? parent)
    {
        if (parent is null)
        {
            ParentId = null;
            Depth = 1;
            return;
        }

        if (parent.TenantId != TenantId)
        {
            throw new DomainException("Parent category belongs to another business.");
        }

        if (parent.Id == Id)
        {
            throw new DomainException("A category can't be its own parent.");
        }

        if (parent.Depth >= MaxDepth)
        {
            throw new DomainException($"Categories can be at most {MaxDepth} levels deep.");
        }

        ParentId = parent.Id;
        Depth = parent.Depth + 1;
    }
}

/// <summary>Product brand. Flat list.</summary>
public sealed class Brand : AuditableEntity, ITenantOwned
{
    public Brand(Guid id, Guid tenantId, string name, DateTimeOffset createdAt, Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Name = Guard.Required(name, "Brand name", 100);
        IsActive = true;
    }

    private Brand() { }

    public Guid TenantId { get; private set; }

    public string Name { get; private set; } = null!;

    public bool IsActive { get; private set; }

    public void Rename(string name, DateTimeOffset now)
    {
        Name = Guard.Required(name, "Brand name", 100);
        Touch(now);
    }

    /// <summary>Sync download: takes the server's copy.</summary>
    public void ApplyRemote(string name, bool isActive, long rowVersion, DateTimeOffset updatedAt)
    {
        Name = Guard.Required(name, "Brand name", 100);
        IsActive = isActive;
        AdoptRemoteVersion(rowVersion, updatedAt);
    }

    public void SetActive(bool active, DateTimeOffset now)
    {
        IsActive = active;
        Touch(now);
    }
}
