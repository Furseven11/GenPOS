using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Identity;

public enum RoleStatus
{
    Active = 1,
    Disabled = 2,
}

/// <summary>A named set of permissions. System roles (Owner, Admin, Manager, Cashier) are seeded per tenant.</summary>
public sealed class Role : AuditableEntity, ITenantOwned
{
    private readonly List<RolePermission> _permissions = [];

    public Role(Guid id, Guid tenantId, string code, string name, bool isSystem, IEnumerable<string> permissions,
        DateTimeOffset createdAt, Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Code = Guard.Code(code, "Role code");
        Name = Guard.Required(name, "Role name", 100);
        IsSystem = isSystem;
        Status = RoleStatus.Active;
        ReplacePermissions(permissions);
    }

    private Role() { }

    public Guid TenantId { get; private set; }

    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public bool IsSystem { get; private set; }

    public RoleStatus Status { get; private set; }

    public bool IsOwner => IsSystem && Code == SystemRoles.Owner;

    public IReadOnlyCollection<RolePermission> PermissionEntries => _permissions;

    /// <summary>Owner implicitly has every permission, including ones added in later versions.</summary>
    public bool Grants(string permission) =>
        Status == RoleStatus.Active && (IsOwner || _permissions.Any(p => p.PermissionKey == permission));

    public IReadOnlyList<string> PermissionKeys =>
        IsOwner ? Permissions.All.Select(p => p.Key).ToList() : _permissions.Select(p => p.PermissionKey).Order().ToList();

    public void Rename(string name, DateTimeOffset now)
    {
        if (IsSystem)
        {
            throw new DomainException("System roles can't be renamed.");
        }

        Name = Guard.Required(name, "Role name", 100);
        Touch(now);
    }

    public void SetPermissions(IEnumerable<string> permissions, DateTimeOffset now)
    {
        if (IsOwner)
        {
            throw new DomainException("The Owner role always has every permission and can't be changed.");
        }

        ReplacePermissions(permissions);
        Touch(now);
    }

    /// <summary>
    /// Takes the cloud's copy (Sprint 10 download). System roles keep their name and are never disabled; the Owner role
    /// keeps every permission. Permissions this app version doesn't know yet (from a newer app) are left out. Without a
    /// version (the cloud's copy of the same system role made on another device) the local version stays.
    /// </summary>
    public void ApplyRemote(string name, RoleStatus status, IEnumerable<string> permissions, long? rowVersion, DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        if (!IsSystem)
        {
            Name = Guard.Required(name, "Role name", 100);
            Status = Enum.IsDefined(status) ? status : throw new DomainException("Unknown role status.");
        }

        if (!IsOwner)
        {
            ReplacePermissions(permissions.Where(Permissions.IsKnown));
        }

        if (rowVersion is { } v)
        {
            AdoptRemoteVersion(v, updatedAt);
        }
    }

    /// <summary>
    /// Repairs a built-in role that an app before 0.28.0 saved as a custom one: it was downloaded before this device had made
    /// its own built-in roles. Without this the Owner role would not count as Owner.
    /// </summary>
    public void RestoreSystem()
    {
        if (!SystemRoles.Defaults.Any(d => d.Code == Code))
        {
            throw new DomainException("Only a built-in role can be a system role.");
        }

        IsSystem = true;
        Status = RoleStatus.Active;
    }

    public void Disable(DateTimeOffset now)
    {
        if (IsSystem)
        {
            throw new DomainException("System roles can't be disabled.");
        }

        Status = RoleStatus.Disabled;
        Touch(now);
    }

    public void Enable(DateTimeOffset now)
    {
        Status = RoleStatus.Active;
        Touch(now);
    }

    private void ReplacePermissions(IEnumerable<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var keys = permissions.Distinct(StringComparer.Ordinal).ToList();
        var unknown = keys.FirstOrDefault(k => !Permissions.IsKnown(k));
        if (unknown is not null)
        {
            throw new DomainException($"Unknown permission '{unknown}'.");
        }

        _permissions.RemoveAll(p => !keys.Contains(p.PermissionKey));
        foreach (var k in keys.Where(k => _permissions.All(p => p.PermissionKey != k)))
        {
            _permissions.Add(new RolePermission(k));
        }
    }
}

/// <summary>One permission key granted by a role (child row of <see cref="Role"/>).</summary>
public sealed class RolePermission
{
    internal RolePermission(string permissionKey) => PermissionKey = permissionKey;

    private RolePermission() { }

    public string PermissionKey { get; private set; } = null!;
}
