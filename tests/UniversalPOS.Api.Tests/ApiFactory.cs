using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application;
using UniversalPOS.Application.Devices;
using UniversalPOS.Infrastructure;
using UniversalPOS.Infrastructure.Postgres;
using UniversalPOS.TestSupport;

namespace UniversalPOS.Api.Tests;

/// <summary>Runs the real Cloud API against a throwaway PostgreSQL container.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly CloudTestDatabase _database = new();
    private ServiceProvider? _support;

    /// <summary>Generated per test run; never a real key.</summary>
    private static readonly string SigningKeyPem = UniversalPOS.Cloud.Api.Auth.DeviceTokenSigningKey.GeneratePem();

    /// <summary>All accounts' rows (superuser), for checks in tests. The API itself runs as tm_api.</summary>
    public string ConnectionString => _database.ConnectionString;

    /// <summary>The server's admin commands: same handlers, tm_support login (sees every account).</summary>
    public AsyncServiceScope SupportScope()
    {
        if (_support is null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddUniversalPosServerApplication();
            services.AddUniversalPosPostgres(_database.As("tm_support"));
            services.AddUniversalPosSecurity();
            services.AddSingleton(new DeviceTokenOptions());
            _support = services.BuildServiceProvider();
        }

        return _support.CreateAsyncScope();
    }

    private ServiceProvider? _portal;

    /// <summary>The folder with product pictures that the API and the portal share.</summary>
    public string Pictures { get; } = Path.Combine(Path.GetTempPath(), "upos-pictures", Guid.NewGuid().ToString("N"));

    /// <summary>The owner portal's handlers for one signed-in owner: same registrations and login (tm_portal) as the portal itself.</summary>
    public AsyncServiceScope PortalScope(Guid tenantId)
    {
        if (_portal is null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddUniversalPosPortalApplication();
            services.AddSingleton<UniversalPOS.Application.Sync.IPictureShelf>(new UniversalPOS.Infrastructure.Postgres.Sync.PictureShelf(Pictures));
            services.AddUniversalPosPortalData(_database.As("tm_portal"));
            services.AddUniversalPosSecurity();
            services.AddSingleton(new DeviceTokenOptions());
            _portal = services.BuildServiceProvider();
        }

        var scope = _portal.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Abstractions.Devices.ITenantScope>().Enter(tenantId);
        return scope;
    }

    /// <summary>Overrides for a test that needs different settings (e.g. low rate limits).</summary>
    public Dictionary<string, string?> Settings { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Cloud", _database.As("tm_api"));
        builder.UseSetting("Sync:ProcessInbox", "false"); // tests run the inbox processor themselves
        builder.UseSetting("Pictures:Path", Pictures);
        builder.UseSetting("Auth:DeviceTokens:SigningKeyPem", SigningKeyPem);
        builder.UseSetting("RateLimits:EnrolPerMinute", "1000");
        builder.UseSetting("RateLimits:TokenPerMinute", "1000");
        builder.UseSetting("RateLimits:SyncPerMinute", "1000");
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
    }

    public Task InitializeAsync() => _database.StartAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        if (_support is not null)
        {
            await _support.DisposeAsync();
        }

        await _database.DisposeAsync();
        if (Directory.Exists(Pictures))
        {
            Directory.Delete(Pictures, true);
        }
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}
