using Microsoft.AspNetCore.TestHost;
using UniversalPOS.Admin.Portal;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.TestSupport;
using UniversalPOS.Infrastructure.Postgres.Persistence;

namespace UniversalPOS.Portal.Tests;

/// <summary>Runs the real portal against a throwaway PostgreSQL with the cloud tables migrated.</summary>
public sealed class PortalFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly CloudTestDatabase _database = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Cloud", _database.As("tm_portal"));
        builder.UseSetting("Portal:RequireHttps", "false");
        builder.UseSetting("Portal:Limits:SignInPer5Minutes", "10000"); // all tests come from one address
        builder.UseSetting("Portal:Limits:SignUpPerHour", "10000");
        builder.UseSetting("Portal:Limits:ReadsPerMinute", "1000000");
        builder.UseSetting("Test:AllAccounts", _database.ConnectionString);
        builder.ConfigureTestServices(s => s.AddSingleton(new OrderAddress("order.test.example", hasRobotCheck: true)));
    }

    public Task InitializeAsync() => _database.StartAsync();

    /// <summary>All accounts' rows (superuser), to arrange and check. The portal itself runs as tm_portal.</summary>
    public CloudDbContext OpenAll() => _database.OpenAll();

    /// <summary>The same for a portal made from this one with other settings.</summary>
    public static CloudDbContext OpenAll(WebApplicationFactory<Program> portal) =>
        new(CloudTestDatabase.CloudOptions(portal.Services.GetRequiredService<IConfiguration>()["Test:AllAccounts"]!));

    public AsyncServiceScope Scope() => Services.CreateAsyncScope();

    /// <summary>A request of a signed-in owner of this account.</summary>
    public AsyncServiceScope Scope(Guid tenantId)
    {
        var scope = Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantScope>().Enter(tenantId);
        return scope;
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class PortalCollection : ICollectionFixture<PortalFactory>
{
    public const string Name = "portal";
}
