using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>An owner (later: manager) who signs in to the web portal. Belongs to exactly one business.</summary>
public sealed class PortalUser : IdentityUser<Guid>
{
    public Guid TenantId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Set for a new user with a temporary password; cleared when they choose their own and set up the authenticator.</summary>
    public bool MustFinishSetup { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Append-only, hash-chained portal audit row (no UPDATE or DELETE anywhere in code).</summary>
public sealed class PortalAuditRecord
{
    public long Id { get; set; }
    public Guid? TenantId { get; set; }
    public Guid? UserId { get; set; }
    public string Action { get; set; } = null!;
    public string? Detail { get; set; }
    public DateTimeOffset At { get; set; }
    public string PrevHash { get; set; } = null!;
    public string Hash { get; set; } = null!;
}

/// <summary>Portal users, roles and audit (schema <c>portal</c>), apart from the sync and device tables.</summary>
public sealed class PortalIdentityDbContext(DbContextOptions<PortalIdentityDbContext> options)
    : IdentityDbContext<PortalUser, IdentityRole<Guid>, Guid>(options)
{
    public const string Schema = "portal";

    public DbSet<PortalAuditRecord> Audit => Set<PortalAuditRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
        builder.Entity<PortalUser>(b =>
        {
            b.Property(x => x.DisplayName).HasMaxLength(120);
            b.HasIndex(x => x.TenantId);
        });
        builder.Entity<PortalAuditRecord>(b =>
        {
            b.ToTable("audit_log");
            b.Property(x => x.Action).HasMaxLength(64);
            b.Property(x => x.Detail).HasMaxLength(500);
            b.Property(x => x.PrevHash).HasMaxLength(64);
            b.Property(x => x.Hash).HasMaxLength(64);
            b.HasIndex(x => new { x.TenantId, x.At });
        });
    }
}

internal sealed class PortalAuditLog(PortalIdentityDbContext db, IClock clock) : IPortalAuditLog
{
    public async Task WriteAsync(Guid? tenantId, Guid? userId, string action, string? detail, CancellationToken cancellationToken = default)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async ct =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // The chain runs over all accounts, so reading its end and adding to it go through the database's own functions.
            var prev = (await db.Database.SqlQuery<string?>($"SELECT portal.lock_audit() AS \"Value\"").ToListAsync(ct)).Single()
                       ?? new string('0', 64);
            var now = clock.UtcNow;
            var at = now.AddTicks(-(now.Ticks % 10)); // PostgreSQL keeps microseconds: hash what is stored
            var cut = detail is { Length: > 500 } ? detail[..500] : detail;
            await db.Database.ExecuteSqlAsync(
                $"SELECT portal.append_audit({tenantId}, {userId}, {action}, {cut}, {at}, {prev}, {HashOf(prev, tenantId, userId, action, cut, at)})", ct);
            await tx.CommitAsync(ct);
        }, cancellationToken);
    }

    public static string HashOf(string prev, Guid? tenantId, Guid? userId, string action, string? detail, DateTimeOffset at) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{prev}|{tenantId}|{userId}|{action}|{detail}|{at.UtcDateTime:O}")));
}
