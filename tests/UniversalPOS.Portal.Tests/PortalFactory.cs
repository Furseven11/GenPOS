using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Portal.Tests;

/// <summary>Runs the real portal against a throwaway PostgreSQL with the cloud tables migrated.</summary>
public sealed class PortalFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").WithDatabase("portal_test").Build();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Cloud", _postgres.GetConnectionString());
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
        builder.UseSetting("Portal:RequireHttps", "false");
    }

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await using var db = new CloudDbContext(new DbContextOptionsBuilder<CloudDbContext>()
            .UseNpgsql(_postgres.GetConnectionString(), n => n.MigrationsHistoryTable("__ef_migrations_history", CloudDbContext.PlatformSchema))
            .UseSnakeCaseNamingConvention().Options);
        await db.Database.MigrateAsync();
        _ = Services; // starts the host, which applies the portal migrations
    }

    public AsyncServiceScope Scope() => Services.CreateAsyncScope();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class PortalCollection : ICollectionFixture<PortalFactory>
{
    public const string Name = "portal";
}
