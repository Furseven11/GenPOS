using UniversalPOS.Cloud.Api;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace UniversalPOS.Api.Tests;

/// <summary>Sprint 11 Step 4: the server owner's account and plan commands.</summary>
[Collection(ApiCollection.Name)]
public sealed class AccountCliTests(ApiFactory factory)
{
    private async Task<string> RunAsync(params string[] args)
    {
        await using var scope = factory.SupportScope();
        await using var output = new StringWriter();
        (await AccountCli.TryRunAsync(scope.ServiceProvider, ["admin", .. args], output, default)).ShouldBe(0);
        return output.ToString();
    }

    private Task<ArgumentException> RefusedAsync(params string[] args) => Should.ThrowAsync<ArgumentException>(() => RunAsync(args));

    private async Task<DateTimeOffset?> EndsAsync(string business)
    {
        await using var scope = factory.SupportScope();
        var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();
        return await db.Accounts.Where(a => db.Tenants.Any(t => t.Id == a.TenantId && t.Code == business)).Select(a => a.EndsAt).SingleAsync();
    }

    private async Task<string> TrialAsync()
    {
        using var device = new TestDevice(factory) { HardwareHash = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) };
        var business = TestDevice.NewBusiness();
        await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness, plan: "TRIAL"), business);
        return business.TenantCode.ToUpperInvariant();
    }

    private static TimeSpan Close => TimeSpan.FromMinutes(1);

    [Fact]
    public async Task Trial_can_be_extended_moved_to_paid_and_suspended()
    {
        var business = await TrialAsync();
        Line(await RunAsync("account", "list"), business).ShouldContain("active");
        (await RunAsync("account", "extend", "--business", business, "--days", "15")).ShouldContain("ends");
        (await EndsAsync(business))!.Value.ShouldBe(DateTimeOffset.UtcNow.AddDays(45), Close);

        await RunAsync("account", "suspend", "--business", business);
        Line(await RunAsync("account", "list"), business).ShouldContain("SUSPENDED");
        await RunAsync("account", "resume", "--business", business);

        (await RunAsync("account", "set-plan", "--business", business, "--plan", "paid")).ShouldContain("no end date");
        (await EndsAsync(business)).ShouldBeNull();
        (await RefusedAsync("account", "extend", "--business", business, "--days", "5")).Message.ShouldContain("no end date");
        await RunAsync("account", "set-plan", "--business", business, "--plan", "PAID", "--days", "365");
        (await EndsAsync(business))!.Value.ShouldBe(DateTimeOffset.UtcNow.AddDays(365), Close);
    }

    [Fact]
    public async Task An_ended_trial_gets_its_extra_days_from_today()
    {
        var business = await TrialAsync();
        await using (var scope = factory.SupportScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();
            await db.Accounts.Where(a => db.Tenants.Any(t => t.Id == a.TenantId && t.Code == business))
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.EndsAt, DateTimeOffset.UtcNow.AddDays(-3)));
        }

        Line(await RunAsync("account", "list"), business).ShouldContain("grace days");
        await RunAsync("account", "extend", "--business", business, "--days", "10");
        (await EndsAsync(business))!.Value.ShouldBe(DateTimeOffset.UtcNow.AddDays(10), Close);
    }

    [Fact]
    public async Task Modules_are_added_with_or_without_an_end_date_and_removed()
    {
        var business = await TrialAsync();
        (await RunAsync("account", "modules", "--business", business)).ShouldContain("no   fastfood");
        (await RunAsync("account", "add-module", "--business", business, "--module", "fastfood", "--days", "90")).ShouldContain("yes  fastfood");
        (await RunAsync("account", "remove-module", "--business", business, "--module", "store")).ShouldContain("no   store");
        (await RefusedAsync("account", "remove-module", "--business", business, "--module", "fastfood")).Message.ShouldContain("nothing to sell with");
        (await RefusedAsync("account", "add-module", "--business", business, "--module", "teleport")).Message.ShouldContain("teleport");
        (await RefusedAsync("account", "remove-module", "--business", business, "--module", "store", "--days", "3")).Message.ShouldContain("--days");
        (await RunAsync("account", "add-module", "--business", business, "--module", "store")).ShouldContain("yes  store");
    }

    [Fact]
    public async Task Plans_are_settings_and_mistakes_are_refused()
    {
        var code = "P" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        (await RefusedAsync("plan", "set", code, "--devices", "3")).Message.ShouldContain("--new");
        (await RunAsync("plan", "set", code, "--new", "--name", "Two stores", "--stores", "2", "--devices", "3", "--features", "food,credit", "--grace", "5"))
            .ShouldContain("stores 2, devices 3, days no limit, grace 5, features food,credit");
        (await RunAsync("plan", "set", code, "--devices", "none", "--features", "all")).ShouldContain("devices no limit, days no limit, grace 5, features all");
        (await RefusedAsync("plan", "set", code, "--features", "food,teleport")).Message.ShouldContain("teleport");
        (await RefusedAsync("plan", "set", code, "--devices", "many")).Message.ShouldContain("--devices");
        (await RefusedAsync("account", "extend", "--business", "NO-SUCH", "--days", "5")).Message.ShouldContain("NO-SUCH");
        (await RefusedAsync("account", "extend", "--days", "5")).Message.ShouldContain("--business");
        (await RunAsync("plan", "list")).ShouldContain("Two stores");
        await using var scope = factory.SupportScope();
        (await AccountCli.TryRunAsync(scope.ServiceProvider, ["admin", "account", "delete"], TextWriter.Null, default)).ShouldBeNull();
    }

    private static string Line(string output, string business) => output.Split('\n').Single(l => l.Contains($"  {business} ", StringComparison.Ordinal)); // after the client number
}
