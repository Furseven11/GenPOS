using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface IUserRepository
{
    Task<User?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <param name="normalizedUsername">Lower-case username (see <see cref="User.NormalizeUsername"/>).</param>
    Task<User?> GetByUsernameAsync(Guid tenantId, string normalizedUsername, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<User>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<bool> AnyAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(User user);
}

public interface IRoleRepository
{
    Task<Role?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Role>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(Role role);
}

/// <summary>
/// Versioned security settings per tenant. Each save adds a new version (history is kept);
/// the newest version in effect is returned.
/// </summary>
public interface ISecuritySettingsRepository
{
    Task<SecuritySettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task SaveAsync(Guid tenantId, SecuritySettings settings, Guid? changedBy, CancellationToken cancellationToken = default);
}

public sealed record AuditLogQuery(
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    Guid? UserId = null,
    string? ActionPrefix = null,
    int Take = 200);

public sealed record AuditLogItem(
    long Sequence,
    DateTimeOffset OccurredAt,
    string Action,
    string EntityType,
    Guid EntityId,
    Guid? UserId,
    Guid? BranchId,
    string? OldValues,
    string? NewValues,
    Guid Id = default,
    Guid? DeviceId = null);

public interface IAuditLogQueries
{
    Task<IReadOnlyList<AuditLogItem>> ListAsync(AuditLogQuery query, CancellationToken cancellationToken = default);

    /// <summary>The entries after a place in the trail, oldest first (sent to the owner's portal, docs/SPRINT-35.md).</summary>
    Task<IReadOnlyList<AuditLogItem>> AfterAsync(long sequence, int max, CancellationToken cancellationToken = default);
}
