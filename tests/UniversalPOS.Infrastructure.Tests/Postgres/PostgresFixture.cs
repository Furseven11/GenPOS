using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Infrastructure.Tests.Postgres;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("universalpos_test")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public CloudDbContext CreateContext() => new(new DbContextOptionsBuilder<CloudDbContext>()
        .UseNpgsql(ConnectionString, npg => npg.MigrationsHistoryTable("__ef_migrations_history", CloudDbContext.PlatformSchema))
        .UseSnakeCaseNamingConvention()
        .Options);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
