using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class UserRepository(LocalDbContext db) : IUserRepository
{
    public Task<User?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

    public async Task<User?> GetByUsernameAsync(Guid tenantId, string normalizedUsername, CancellationToken cancellationToken = default) =>
        db.Users.Local.FirstOrDefault(u => u.TenantId == tenantId && u.Username == normalizedUsername)
        ?? await db.Users.FirstOrDefaultAsync(u => u.TenantId == tenantId && u.Username == normalizedUsername, cancellationToken);

    public async Task<IReadOnlyList<User>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Users.Where(u => u.TenantId == tenantId).ToListAsync(cancellationToken);

    public async Task<bool> AnyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        db.Users.Local.Any(u => u.TenantId == tenantId) || await db.Users.AnyAsync(u => u.TenantId == tenantId, cancellationToken);

    public void Add(User user) => db.Users.Add(user);
}

internal sealed class RoleRepository(LocalDbContext db) : IRoleRepository
{
    public Task<Role?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Roles.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

    /// <summary>Includes roles staged in the current unit of work (seeding and the first user happen together).</summary>
    public async Task<IReadOnlyList<Role>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var saved = await db.Roles.Where(r => r.TenantId == tenantId).ToListAsync(cancellationToken);
        var staged = db.Roles.Local.Where(r => r.TenantId == tenantId && saved.All(s => s.Id != r.Id));
        return [.. saved, .. staged];
    }

    public void Add(Role role) => db.Roles.Add(role);
}

internal sealed class SecuritySettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : ISecuritySettingsRepository
{
    internal const string Key = "security";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<SecuritySettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Key == Key)
            .ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null ? SecuritySettings.Default : Deserialize(current.Value);
    }

    public async Task SaveAsync(Guid tenantId, SecuritySettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var saved = await db.BusinessSettings.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Key == Key)
            .Select(s => (int?)s.Version)
            .MaxAsync(cancellationToken) ?? 0;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).Select(s => s.Version).DefaultIfEmpty(0).Max();
        var now = clock.UtcNow;
        db.BusinessSettings.Add(new BusinessSettingRecord
        {
            Id = ids.NewId(),
            TenantId = tenantId,
            Key = Key,
            Value = JsonSerializer.Serialize(new Dto(settings.MaxFailedAttempts, settings.AutoLockMinutes, settings.MinPinLength,
                settings.ApprovalValidSeconds, settings.RevokedGraceHours, settings.SignInStyle), Json),
            Version = Math.Max(saved, staged) + 1,
            EffectiveFrom = now,
            CreatedAt = now,
            CreatedBy = changedBy,
        });
    }

    private static SecuritySettings Deserialize(string json)
    {
        var d = JsonSerializer.Deserialize<Dto>(json, Json) ?? throw new InvalidOperationException("Corrupt security settings.");
        return new SecuritySettings(d.MaxFailedAttempts, d.AutoLockMinutes, d.MinPinLength, d.ApprovalValidSeconds,
            d.RevokedGraceHours, d.SignInStyle);
    }

    private sealed record Dto(int MaxFailedAttempts, int AutoLockMinutes, int MinPinLength, int ApprovalValidSeconds,
        int RevokedGraceHours, SignInStyle SignInStyle);
}

internal sealed class AuditLogQueries(LocalDbContext db) : IAuditLogQueries
{
    public async Task<IReadOnlyList<AuditLogItem>> ListAsync(AuditLogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.AuditLogs.AsNoTracking().AsQueryable();
        if (query.UserId is { } userId)
        {
            q = q.Where(a => a.UserId == userId);
        }

        if (!string.IsNullOrWhiteSpace(query.ActionPrefix))
        {
            q = q.Where(a => a.Action.StartsWith(query.ActionPrefix));
        }

        // Timestamps are stored as sortable UTC strings, so the period is filtered in the database: nothing in it is left out.
        if (query.From is { } from)
        {
            q = q.Where(a => a.OccurredAt >= from);
        }

        if (query.To is { } to)
        {
            q = q.Where(a => a.OccurredAt <= to);
        }

        var rows = await q.OrderByDescending(a => a.Sequence).Take(query.Take).ToListAsync(cancellationToken);
        return rows
            .Select(a => new AuditLogItem(a.Sequence, a.OccurredAt, a.Action, a.EntityType, a.EntityId, a.UserId, a.BranchId,
                a.OldValues, a.NewValues))
            .ToList();
    }

    public async Task<IReadOnlyList<AuditLogItem>> AfterAsync(long sequence, int max, CancellationToken cancellationToken = default) =>
        await db.AuditLogs.AsNoTracking().Where(a => a.Sequence > sequence).OrderBy(a => a.Sequence).Take(max)
            .Select(a => new AuditLogItem(a.Sequence, a.OccurredAt, a.Action, a.EntityType, a.EntityId, a.UserId, a.BranchId,
                a.OldValues, a.NewValues, a.Id, a.DeviceId))
            .ToListAsync(cancellationToken);
}
