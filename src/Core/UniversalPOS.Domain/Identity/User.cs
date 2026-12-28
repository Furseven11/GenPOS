using System.Text.RegularExpressions;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Identity;

public enum UserStatus
{
    Active = 1,
    Disabled = 2,
}

public enum SignInFailureOutcome
{
    /// <summary>Wrong credential, user still allowed to try again.</summary>
    Counted = 1,

    /// <summary>This failure reached the limit and locked the user.</summary>
    LockedNow = 2,
}

/// <summary>
/// A person who signs in to the POS. Account-wide (tenant), with access to one or more branches and
/// roles per branch. Never deleted, only disabled, because audit entries and sales reference users.
/// Credential hashes are opaque strings produced by the Application layer's hasher.
/// </summary>
public sealed partial class User : AuditableEntity, ITenantOwned
{
    private readonly List<UserBranch> _branches = [];
    private readonly List<UserRoleAssignment> _roles = [];

    public User(Guid id, Guid tenantId, string username, string displayName, DateTimeOffset createdAt, Guid? createdBy = null)
        : base(id, createdAt, createdBy)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        Username = NormalizeUsername(username);
        DisplayName = Guard.Required(displayName, "Display name", 100);
        Status = UserStatus.Active;
    }

    private User() { }

    public Guid TenantId { get; private set; }

    /// <summary>Lower case, unique per tenant.</summary>
    public string Username { get; private set; } = null!;

    public string DisplayName { get; private set; } = null!;

    public string? PinHash { get; private set; }

    public string? PasswordHash { get; private set; }

    public UserStatus Status { get; private set; }

    public int FailedAttempts { get; private set; }

    public DateTimeOffset? LockedAt { get; private set; }

    public DateTimeOffset? LastSignInAt { get; private set; }

    public bool IsLocked => LockedAt is not null;

    public bool IsActive => Status == UserStatus.Active;

    public IReadOnlyCollection<UserBranch> Branches => _branches;

    public IReadOnlyCollection<UserRoleAssignment> RoleAssignments => _roles;

    /// <summary>3–32 characters: letters, digits, dot, underscore. Compared case-insensitively.</summary>
    public static string NormalizeUsername(string? username)
    {
        var u = Guard.Required(username, "Username", 32).ToLowerInvariant();
        if (u.Length < 3 || !UsernamePattern().IsMatch(u))
        {
            throw new DomainException("Username must be 3–32 letters, digits, dots or underscores, e.g. maria.santos.");
        }

        return u;
    }

    public bool HasBranch(Guid branchId) => _branches.Any(b => b.BranchId == branchId);

    /// <summary>Role ids that apply at <paramref name="branchId"/> (branch-specific or all-branch assignments).</summary>
    public IEnumerable<Guid> RoleIdsAt(Guid branchId) =>
        _roles.Where(r => r.BranchId is null || r.BranchId == branchId).Select(r => r.RoleId).Distinct();

    public void Rename(string displayName, DateTimeOffset now)
    {
        DisplayName = Guard.Required(displayName, "Display name", 100);
        Touch(now);
    }

    public void SetPinHash(string pinHash, DateTimeOffset now)
    {
        PinHash = Guard.Required(pinHash, nameof(pinHash), 512);
        Touch(now);
    }

    public void SetPasswordHash(string? passwordHash, DateTimeOffset now)
    {
        PasswordHash = Guard.Optional(passwordHash, nameof(passwordHash), 512);
        Touch(now);
    }

    /// <summary>Replaces a hash after a successful verify when the hashing parameters changed.</summary>
    public void UpgradeHashes(string? pinHash, string? passwordHash)
    {
        if (pinHash is not null)
        {
            PinHash = pinHash;
        }

        if (passwordHash is not null)
        {
            PasswordHash = passwordHash;
        }
    }

    /// <summary>
    /// Sets the PIN and password this user has on this device only. The shared record does not change, so its version stays
    /// and nothing has to be uploaded.
    /// </summary>
    public void SetDeviceCredentials(string pinHash, string passwordHash)
    {
        PinHash = Guard.Required(pinHash, nameof(pinHash), 512);
        PasswordHash = Guard.Required(passwordHash, nameof(passwordHash), 512);
        Unlock();
    }

    /// <summary>Sets the branches this user can work in. At least one is required.</summary>
    public void SetBranches(IEnumerable<Guid> branchIds, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(branchIds);
        var ids = branchIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0)
        {
            throw new DomainException("A user needs access to at least one branch.");
        }

        _branches.RemoveAll(b => !ids.Contains(b.BranchId));
        foreach (var id in ids.Where(id => !HasBranch(id)))
        {
            _branches.Add(new UserBranch(id));
        }

        // Roles scoped to a branch the user no longer has are removed with it.
        _roles.RemoveAll(r => r.BranchId is { } b && !ids.Contains(b));
        Touch(now);
    }

    /// <summary>Replaces role assignments. A branch-scoped role needs access to that branch.</summary>
    public void SetRoles(IEnumerable<(Guid RoleId, Guid? BranchId)> assignments, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        var list = assignments.Distinct().ToList();
        if (list.Count == 0)
        {
            throw new DomainException("A user needs at least one role.");
        }

        foreach (var (roleId, branchId) in list)
        {
            Guard.NotEmpty(roleId, nameof(roleId));
            if (branchId is { } b && !HasBranch(b))
            {
                throw new DomainException("A role can only be given for a branch the user has access to.");
            }
        }

        _roles.Clear();
        _roles.AddRange(list.Select(a => new UserRoleAssignment(a.RoleId, a.BranchId)));
        Touch(now);
    }

    public SignInFailureOutcome RecordFailedSignIn(int maxAttempts, DateTimeOffset now)
    {
        if (maxAttempts < 1)
        {
            throw new DomainException("maxAttempts must be positive.");
        }

        FailedAttempts++;
        if (!IsLocked && FailedAttempts >= maxAttempts)
        {
            LockedAt = Guard.Utc(now, nameof(now));
            return SignInFailureOutcome.LockedNow;
        }

        return SignInFailureOutcome.Counted;
    }

    public void RecordSuccessfulSignIn(DateTimeOffset now)
    {
        if (!IsActive)
        {
            throw new DomainException("A disabled user can't sign in.");
        }

        FailedAttempts = 0;
        LockedAt = null;
        LastSignInAt = Guard.Utc(now, nameof(now));
    }

    public void Unlock()
    {
        FailedAttempts = 0;
        LockedAt = null;
    }

    /// <summary>
    /// Takes the cloud's copy (Sprint 10 download): name, status, store access and roles. PIN, password, lockout and
    /// sign-in times are this device's own and stay as they are. Same rules as <see cref="SetBranches"/>/<see cref="SetRoles"/>.
    /// </summary>
    public void ApplyRemote(string displayName, UserStatus status, IEnumerable<Guid> branchIds, IEnumerable<(Guid RoleId, Guid? BranchId)> roles,
        long rowVersion, DateTimeOffset updatedAt)
    {
        if (!Enum.IsDefined(status))
        {
            throw new DomainException("Unknown user status.");
        }

        DisplayName = Guard.Required(displayName, "Display name", 100);
        Status = status;
        SetBranches(branchIds, updatedAt);
        SetRoles(roles, updatedAt);
        AdoptRemoteVersion(rowVersion, updatedAt);
    }

    /// <summary>PIN reset from the portal: the PIN stops working here until a manager sets a new one on this device.</summary>
    public void ClearPin()
    {
        PinHash = null;
        Unlock();
    }

    /// <summary>Removes the password (reset from the portal); a manager sets a new one on the device.</summary>
    public void ClearPassword()
    {
        PasswordHash = null;
        Unlock();
    }

    public void Disable(DateTimeOffset now)
    {
        Status = UserStatus.Disabled;
        Touch(now);
    }

    public void Enable(DateTimeOffset now)
    {
        Status = UserStatus.Active;
        Touch(now);
    }

    [GeneratedRegex("^[a-z0-9._]+$", RegexOptions.CultureInvariant)]
    private static partial Regex UsernamePattern();
}

/// <summary>Branch access of a user (child row of <see cref="User"/>).</summary>
public sealed class UserBranch
{
    internal UserBranch(Guid branchId) => BranchId = branchId;

    private UserBranch() { }

    public Guid BranchId { get; private set; }
}

/// <summary>A role given to a user for one branch, or for all branches when <see cref="BranchId"/> is null.</summary>
public sealed class UserRoleAssignment
{
    internal UserRoleAssignment(Guid roleId, Guid? branchId)
    {
        RoleId = roleId;
        BranchId = branchId;
    }

    private UserRoleAssignment() { }

    public Guid RoleId { get; private set; }

    public Guid? BranchId { get; private set; }
}
