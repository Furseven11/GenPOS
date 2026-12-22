using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Testcontainers.PostgreSql;

namespace UniversalPOS.Api.Tests;

/// <summary>Runs the real Cloud API against a throwaway PostgreSQL container.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("universalpos_api_test")
        .Build();

    /// <summary>Generated per test run; never a real key.</summary>
    private static readonly string SigningKeyPem = UniversalPOS.Cloud.Api.Auth.DeviceTokenSigningKey.GeneratePem();

    public string ConnectionString => _postgres.GetConnectionString();

    /// <summary>Overrides for a test that needs different settings (e.g. low rate limits).</summary>
    public Dictionary<string, string?> Settings { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Cloud", _postgres.GetConnectionString());
        builder.UseSetting("Database:ApplyMigrationsOnStartup", "true");
        builder.UseSetting("Sync:ProcessInbox", "false"); // tests run the inbox processor themselves
        builder.UseSetting("Auth:DeviceTokens:SigningKeyPem", SigningKeyPem);
        builder.UseSetting("RateLimits:EnrolPerMinute", "1000");
        builder.UseSetting("RateLimits:TokenPerMinute", "1000");
        builder.UseSetting("RateLimits:SyncPerMinute", "1000");
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
    }

    public Task InitializeAsync() => _postgres.StartAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}
