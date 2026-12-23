using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace UniversalPOS.Infrastructure.Postgres.Provider;

/// <summary>
/// Someone of the provider (us), who signs in to the provider portal (docs/SPRINT-16.md). Never a store owner: owners are
/// <see cref="Portal.PortalUser"/> in another schema, with another website and another database login.
/// </summary>
public sealed class ProviderUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The password is the temporary one from the server command and there is no authenticator yet.</summary>
    public bool MustFinishSetup { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Hash of the last accepted authenticator code: a code works once, also when somebody saw it being typed.</summary>
    public string? LastCodeHash { get; set; }

    public DateTimeOffset? LastCodeAt { get; set; }
}

/// <summary><c>provider.clients</c>: what the provider writes down about a client. No other login can read it.</summary>
public sealed class ProviderClientRecord
{
    public Guid AccountId { get; set; }
    public string BusinessName { get; set; } = string.Empty;
    public string OwnerName { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// The provider portal's own schema. Everything it knows about clients comes from the functions made in its migrations: the
/// login has no rights on any other table.
/// </summary>
public sealed class ProviderDbContext(DbContextOptions<ProviderDbContext> options) : IdentityUserContext<ProviderUser, Guid>(options)
{
    public const string Schema = "provider";

    public DbSet<ProviderClientRecord> Clients => Set<ProviderClientRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(Schema);
        builder.Entity<ProviderUser>(b =>
        {
            b.Property(x => x.DisplayName).HasMaxLength(120);
            b.Property(x => x.LastCodeHash).HasMaxLength(64);
        });
        builder.Entity<ProviderClientRecord>(b =>
        {
            b.ToTable("clients");
            b.HasKey(x => x.AccountId);
            b.Property(x => x.AccountId).ValueGeneratedNever();
            b.Property(x => x.BusinessName).HasMaxLength(200);
            b.Property(x => x.OwnerName).HasMaxLength(120);
            b.Property(x => x.Phone).HasMaxLength(40);
            b.Property(x => x.Note).HasMaxLength(1000);
        });
    }

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.UseNpgsql(connectionString, npg => npg.MigrationsHistoryTable("__ef_migrations_history", Schema)).UseSnakeCaseNamingConvention();
    }
}

/// <summary>Used only by <c>dotnet ef</c> for the provider migrations.</summary>
internal sealed class DesignTimeProviderDbContextFactory : IDesignTimeDbContextFactory<ProviderDbContext>
{
    public ProviderDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ProviderDbContext>();
        ProviderDbContext.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Cloud") ?? "Host=localhost;Database=universalpos_dev");
        return new ProviderDbContext(options.Options);
    }
}
