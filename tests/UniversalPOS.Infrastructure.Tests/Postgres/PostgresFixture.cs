using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.TestSupport;

namespace UniversalPOS.Infrastructure.Tests.Postgres;

public sealed class PostgresFixture : IAsyncLifetime
{
    public CloudTestDatabase Database { get; } = new();

    /// <summary>All accounts' rows, as the superuser.</summary>
    public CloudDbContext CreateContext() => Database.OpenAll();

    public Task InitializeAsync() => Database.StartAsync();

    public Task DisposeAsync() => Database.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
