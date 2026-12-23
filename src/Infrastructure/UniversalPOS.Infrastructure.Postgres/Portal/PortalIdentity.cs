using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Portal;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>An owner who signs in to the web portal. Belongs to exactly one business, once their first device is linked.</summary>
public sealed class PortalUser : IdentityUser<Guid>
{
    /// <summary>The business. Null after sign-up until the first device is linked.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The account made by sign-up (<c>platform.accounts</c>). Null for owners added with the admin command.</summary>
    public Guid? AccountId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Set for a new user with a temporary password; cleared when they choose their own and set up the authenticator.</summary>
    public bool MustFinishSetup { get; set; } = true;

    /// <summary>The password is a temporary one from the admin command: first setup asks for their own.</summary>
    public bool MustChoosePassword { get; set; } = true;

    /// <summary>Which terms and privacy notice they accepted at sign-up, and when.</summary>
    public string? TermsVersion { get; set; }

    public DateTimeOffset? TermsAcceptedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A sign-up waiting for its email code (<c>portal.sign_ups</c>). Becomes a <see cref="PortalUser"/> when the code is typed; removed
/// after 24 hours otherwise. Not unique by email: whoever starts one can only finish it with the code sent to that address.
/// </summary>
public sealed class PortalSignUp
{
    public Guid Id { get; set; }

    /// <summary>Lower case.</summary>
    public string Email { get; set; } = null!;
    public string PasswordHash { get; set; } = null!;

    /// <summary>Null when the address already has an account: the page looks the same, but no code can finish it.</summary>
    public string? CodeHash { get; set; }
    public DateTimeOffset? CodeExpiresAt { get; set; }
    public int WrongCodes { get; set; }
    public string TermsVersion { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One email sent to an address (<c>portal.sign_up_mails</c>), to limit how many it gets. Removed after 24 hours.</summary>
public sealed class PortalSignUpMail
{
    public Guid Id { get; set; }
    public string Email { get; set; } = null!;
    public DateTimeOffset At { get; set; }
}

/// <summary>
/// A one-time link for an owner to choose their own password (<c>portal.owner_invites</c>, docs/SPRINT-16.md). The provider never
/// learns the password. For a new client without a business the provider passes the link on; for everyone else the link is made
/// here and only emailed to the owner, so the provider can't use it to get at a client's records.
/// </summary>
public sealed class PortalOwnerInvite
{
    public Guid Id { get; set; }
    public Guid AccountId { get; set; }

    /// <summary>The owner whose sign-in is reset; null for a first invitation.</summary>
    public Guid? UserId { get; set; }

    /// <summary>Lower case.</summary>
    public string Email { get; set; } = null!;
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>SHA-256 of the code in the link. Null until the portal emails it.</summary>
    public string? CodeHash { get; set; }
    public bool ByEmail { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }

    /// <summary>Used by the owner, or replaced by a newer link.</summary>
    public DateTimeOffset? ClosedAt { get; set; }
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

    public DbSet<PortalSignUp> SignUps => Set<PortalSignUp>();

    public DbSet<PortalOwnerInvite> OwnerInvites => Set<PortalOwnerInvite>();

    public DbSet<PortalSignUpMail> SignUpMails => Set<PortalSignUpMail>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
        builder.Entity<PortalUser>(b =>
        {
            b.Property(x => x.DisplayName).HasMaxLength(120);
            b.Property(x => x.TermsVersion).HasMaxLength(40);
            b.Property(x => x.MustChoosePassword).HasDefaultValue(true).HasSentinel(true);
            b.HasIndex(x => x.TenantId);
            b.HasIndex(x => x.AccountId).IsUnique();
        });
        builder.Entity<PortalSignUp>(b =>
        {
            b.ToTable("sign_ups");
            b.Property(x => x.Email).HasMaxLength(256);
            b.Property(x => x.PasswordHash).HasMaxLength(200);
            b.Property(x => x.CodeHash).HasMaxLength(200);
            b.Property(x => x.TermsVersion).HasMaxLength(40);
            b.HasIndex(x => x.CreatedAt);
        });
        builder.Entity<PortalSignUpMail>(b =>
        {
            b.ToTable("sign_up_mails");
            b.Property(x => x.Email).HasMaxLength(256);
            b.HasIndex(x => new { x.Email, x.At });
        });
        builder.Entity<PortalOwnerInvite>(b =>
        {
            b.ToTable("owner_invites");
            b.Property(x => x.Email).HasMaxLength(256);
            b.Property(x => x.DisplayName).HasMaxLength(120);
            b.Property(x => x.CodeHash).HasMaxLength(64);
            b.HasIndex(x => x.CodeHash).IsUnique();
            b.HasIndex(x => x.AccountId);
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
