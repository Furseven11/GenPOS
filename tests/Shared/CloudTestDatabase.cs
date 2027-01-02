using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Portal;
using UniversalPOS.Infrastructure.Postgres.Provider;

namespace UniversalPOS.TestSupport;

/// <summary>
/// A throwaway cloud database set up like the server: migrated as tm_migrate, with the real logins and rights, so tests run
/// the API and portal under row-level security. Uses Docker, or an existing PostgreSQL when UPOS_TEST_POSTGRES holds a
/// superuser connection string (a new database is made in it).
/// </summary>
public sealed class CloudTestDatabase : IAsyncDisposable
{
    private const string Password = "test-only";
    private PostgreSqlContainer? _container;
    private string _superuser = null!;

    /// <summary>Superuser: sees everything. For arranging and checking in tests only.</summary>
    public string ConnectionString => _superuser;

    public string As(string role) => new NpgsqlConnectionStringBuilder(_superuser) { Username = role, Password = Password }.ConnectionString;

    public async Task StartAsync()
    {
        if (Environment.GetEnvironmentVariable("UPOS_TEST_POSTGRES") is { Length: > 0 } server)
        {
            var name = "upos_" + Guid.NewGuid().ToString("N");
            await RunAsync(server, $"CREATE DATABASE {name}");
            _superuser = new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
        }
        else
        {
            _container = new PostgreSqlBuilder("postgres:17-alpine").WithDatabase("universalpos_test").Build();
            await _container.StartAsync();
            _superuser = _container.GetConnectionString();
        }

        await ApplyRolesAsync();
        await using (var cloud = new CloudDbContext(CloudOptions(As("tm_migrate"))))
        {
            await cloud.Database.MigrateAsync();
        }

        await using (var portal = new PortalIdentityDbContext(new DbContextOptionsBuilder<PortalIdentityDbContext>()
            .UseNpgsql(As("tm_migrate"), n => n.MigrationsHistoryTable("__ef_migrations_history", PortalIdentityDbContext.Schema))
            .UseSnakeCaseNamingConvention().Options))
        {
            await portal.Database.MigrateAsync();
        }

        await using (var provider = new ProviderDbContext(new DbContextOptionsBuilder<ProviderDbContext>()
            .UseNpgsql(As("tm_migrate"), n => n.MigrationsHistoryTable("__ef_migrations_history", ProviderDbContext.Schema))
            .UseSnakeCaseNamingConvention().Options))
        {
            await provider.Database.MigrateAsync();
        }

        await ApplyRolesAsync();
    }

    /// <summary>All accounts' rows, as the superuser.</summary>
    public CloudDbContext OpenAll() => new(CloudOptions(_superuser));

    public static DbContextOptions<CloudDbContext> CloudOptions(string connectionString) => new DbContextOptionsBuilder<CloudDbContext>()
        .UseNpgsql(connectionString, n => n.MigrationsHistoryTable("__ef_migrations_history", CloudDbContext.PlatformSchema))
        .UseSnakeCaseNamingConvention().Options;

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>Runs the real rights file again, as every server update does.</summary>
    public async Task ApplyRolesAsync()
    {
        using var reader = new StreamReader(typeof(CloudTestDatabase).Assembly.GetManifestResourceStream("db-roles.sql")!);
        var sql = await reader.ReadToEndAsync();
        foreach (var role in new[] { "tm_migrate", "tm_api", "tm_portal", "tm_support", "tm_provider", "tm_visit" })
        {
            sql += $"\nALTER ROLE {role} PASSWORD '{Password}';";
        }

        // Roles belong to the whole server: test projects that share one take turns.
        var shared = new NpgsqlConnectionStringBuilder(_superuser) { Database = "postgres", Pooling = false }.ConnectionString;
        await using var turn = new NpgsqlConnection(shared);
        await turn.OpenAsync();
        await using (var cmd = new NpgsqlCommand("SELECT pg_advisory_lock(711)", turn))
        {
            await cmd.ExecuteNonQueryAsync();
        }

        await RunAsync(_superuser, sql);
    }

    private static async Task RunAsync(string connectionString, string sql)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
