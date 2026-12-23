using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Infrastructure.Postgres.Provider;
using UniversalPOS.TestSupport;

namespace UniversalPOS.Provider.Tests;

/// <summary>Runs the real provider portal with its two real database logins.</summary>
public sealed partial class ProviderFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string OwnPassword = "my own very long password";
    private readonly CloudTestDatabase _database = new();

    /// <summary>The portal's clock: a code works once, so each new code in a test needs the next 30 seconds.</summary>
    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Provider", _database.As("tm_provider"));
        builder.UseSetting("ConnectionStrings:Visit", _database.As("tm_visit"));
        builder.UseSetting("Provider:SignInPer5Minutes", "10000");
        builder.ConfigureTestServices(s => s.AddSingleton<IClock>(Clock));
    }

    public Task InitializeAsync() => _database.StartAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }

    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>The server command, with the support login. Returns what it printed.</summary>
    public async Task<string> CommandAsync(params string[] args)
    {
        await using var admin = WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:Provider", _database.As("tm_support")));
        await using var output = new StringWriter();
        await Portal.ProviderCli.RunAsync(admin.Services, ["admin", "provider-user", .. args], output);
        return output.ToString();
    }

    public async Task<(string Email, string Temporary)> PersonAsync()
    {
        var email = $"p{Guid.NewGuid():N}@example.com";
        var printed = await CommandAsync("create", "--email", email, "--name", "Test Provider");
        return (email, Password(printed));
    }

    public static string Password(string printed) => TemporaryPassword().Match(printed).Groups[1].Value;

    /// <summary>A browser that is past the password and the authenticator code.</summary>
    public async Task<(HttpClient Client, string Email)> SignedInAsync()
    {
        var (email, temporary) = await PersonAsync();
        var client = Browser();
        PathOf(await PostAsync(client, "/login", new() { ["email"] = email, ["password"] = temporary })).ShouldBe("/setup");
        await client.GetStringAsync("/setup");
        PathOf(await PostAsync(client, "/setup", new() { ["password"] = OwnPassword, ["confirm"] = OwnPassword, ["code"] = await CodeAsync(email) })).ShouldBe("/");
        Forget(email);
        return (client, email);
    }

    /// <summary>Lets the same 30 seconds' code be used again, as if time had passed.</summary>
    public void Forget(string email) => RowsAsync($"UPDATE provider.\"AspNetUsers\" SET last_code_hash = NULL WHERE email = '{email}' RETURNING ''").GetAwaiter().GetResult();

    /// <summary>Fills in one form of the page as a browser does.</summary>
    /// <param name="form">The form's name when the page has several.</param>
    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, Dictionary<string, string> fields, string? form = null)
    {
        var page = await client.GetStringAsync(path);
        foreach (Match input in HiddenInput().Matches(page))
        {
            fields[input.Groups["name"].Value] = WebUtility.HtmlDecode(input.Groups["value"].Value);
        }

        if (form is not null)
        {
            fields["_handler"] = form;
        }

        using var content = new FormUrlEncodedContent(fields);
        return await client.PostAsync(path, content);
    }

    public static string PathOf(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return new Uri(new Uri("http://localhost"), response.Headers.Location!).AbsolutePath;
    }

    /// <summary>The code the authenticator app would show now (RFC 6238, SHA-1, 30 s, 6 digits).</summary>
    public async Task<string> CodeAsync(string email)
    {
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ProviderUser>>();
        var secret = (await users.GetAuthenticatorKeyAsync((await users.FindByEmailAsync(email))!))!;
        var bits = string.Concat(secret.Select(c => Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c, StringComparison.Ordinal), 2).PadLeft(5, '0')));
        var key = bits.Chunk(8).Where(b => b.Length == 8).Select(b => Convert.ToByte(new string(b), 2)).ToArray();
        var counter = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
#pragma warning disable CA5350 // the authenticator standard uses SHA-1
        var hash = HMACSHA1.HashData(key, counter);
#pragma warning restore CA5350
        var number = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 0xf)) & 0x7fffffff;
        return (number % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>As the superuser, or as a login with a business entered.</summary>
    public async Task<List<string>> RowsAsync(string sql, string? role = null, Guid? tenant = null)
    {
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(role is null ? _database.ConnectionString : _database.As(role)) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"SELECT set_config('tm.tenant_id', '{tenant}', false); {sql}", conn);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await r.NextResultAsync())
        {
            while (await r.ReadAsync())
            {
                rows.Add(r.IsDBNull(0) ? "null" : r.GetValue(0).ToString()!);
            }
        }

        return rows;
    }

    /// <summary>A client with a store, a device and one sale of 1,234.50.</summary>
    public async Task<(Guid Account, Guid Tenant, string Business)> ClientAsync(string plan = "TRIAL")
    {
        var (account, tenant) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var business = "Shop " + tenant.ToString("N")[^8..];
        await RowsAsync($"""
            SET session_replication_role = replica;
            INSERT INTO platform.tenants (id, code, name, status, is_linked_to_cloud, created_at, updated_at, row_version)
                VALUES ('{tenant}', right('{tenant:N}', 12), '{business}', 'Active', true, now(), now(), 1);
            INSERT INTO platform.accounts (id, plan_code, status, tenant_id, owner_email, created_at, started_at, ends_at)
                VALUES ('{account}', '{plan}', 'Active', '{tenant}', '{tenant:N}@example.com', now(), now(), {(plan == "TRIAL" ? "now() + interval '30 days'" : "null")});
            INSERT INTO organization.branches (id, tenant_id, code, name, time_zone, status, created_at, updated_at, row_version)
                VALUES ('{tenant}', '{tenant}', 'MAIN', 'Main store', 'Asia/Manila', 'Active', now(), now(), 1);
            INSERT INTO identity.devices (id, tenant_id, branch_id, device_name, platform, app_version, last_seen_at, created_at, updated_at, row_version)
                VALUES ('{tenant}', '{tenant}', '{tenant}', 'Counter 1', 'Android', '1.0', now(), now(), now(), 1);
            INSERT INTO identity.device_credentials (id, device_id, tenant_id, branch_id, public_key_spki, algorithm, status, enrolled_at)
                VALUES ('{tenant}', '{tenant}', '{tenant}', '{tenant}', 'k', 'ES256', 'Active', now());
            INSERT INTO reporting.sales (id, tenant_id, branch_id, device_id, number, occurred_at, gross, discounts, total, vat, line_count, inbox_event_id,
                special_discounts, vat_exemptions, vatable_sales, vat_exempt_sales, zero_rated_sales, cost_total, channel_commission)
                VALUES ('{tenant}', '{tenant}', '{tenant}', '{tenant}', '1', now(), 1234.5, 0, 1234.5, 0, 1, '{tenant}', 0, 0, 1234.5, 0, 0, 5, 0);
            SELECT '';
            """);
        return (account, tenant, business);
    }

    [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]+)\" value=\"(?<value>[^\"]*)\"")]
    private static partial Regex HiddenInput();

    [GeneratedRegex(@"\(shown once\): (\S+)")]
    private static partial Regex TemporaryPassword();
}

public sealed class TestClock : IClock
{
    public TimeSpan Ahead { get; set; }

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Ahead;
}

[CollectionDefinition(Name)]
public sealed class ProviderCollection : ICollectionFixture<ProviderFactory>
{
    public const string Name = "provider";
}
