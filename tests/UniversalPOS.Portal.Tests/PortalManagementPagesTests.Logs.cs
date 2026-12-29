using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 35: the owner reads what happened on each counter.</summary>
public sealed partial class PortalManagementPagesTests
{
    private static CloudDeviceLogRecord Line(Guid tenant, Guid branch, Guid device, DateTimeOffset at, string action, Guid? user, object facts, string entity = "device",
        Guid? entityId = null, object? before = null)
    {
        var json = JsonSerializer.Serialize(facts);
        return new()
        {
            TenantId = tenant, Id = Guid.CreateVersion7(), BranchId = branch, DeviceId = device, Sequence = 1, OccurredAt = at, ReceivedAt = at, UserId = user, Action = action,
            Kind = DeviceLogKinds.Of(action), NeedsLook = DeviceLogKinds.NeedsLook(action, JsonSerializer.Deserialize<Dictionary<string, string>>(json)), EntityType = entity,
            EntityId = entityId ?? device, Facts = json, Before = before is null ? null : JsonSerializer.Serialize(before),
        };
    }

    private static CloudMasterRecord User(Guid tenant, Guid id, string name) => new()
    {
        TenantId = tenant, Kind = "user", Id = id, RowVersion = 1, UpdatedAt = DateTimeOffset.UtcNow, Origin = "device",
        Payload = JsonSerializer.Serialize(new { id, tenantId = tenant, username = name.ToLowerInvariant(), displayName = name, isActive = true }, Web),
    };

    [Fact]
    public async Task Owner_reads_the_logs_of_each_counter()
    {
        var b = await SignedInAsync();
        var (ana, maria) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var town = Guid.CreateVersion7();
        var product = Guid.CreateVersion7();
        var today = DateTimeOffset.UtcNow;
        await using (var db = factory.OpenAll())
        {
            var branch = await db.Branches.FindAsync(b.Branch2);
            db.Devices.Add(new Device(town, branch!, "Town counter", DevicePlatform.Windows, "0.40.0", today));
            db.MasterRecords.AddRange(User(b.Tenant, ana, "Ana"), User(b.Tenant, maria, "Maria"));
            db.Products.Add(new CloudProductRecord { Id = product, TenantId = b.Tenant, Sku = "000009", Name = "Rice 5 kg", Type = "Stock", BaseUnitId = Guid.CreateVersion7(), IsActive = true, RowVersion = 1 });
            db.DeviceLog.AddRange(
                Line(b.Tenant, b.Main, b.Device, today, "session.signed_in", ana, new { method = "pin" }, "user", ana),
                Line(b.Tenant, b.Main, b.Device, today, "sale.voided", ana, new { sale = "000012", total = "150.5", reason = "Wrong <item>", approvedBy = maria.ToString() }, "sale"),
                Line(b.Tenant, b.Main, b.Device, today, "price.set", maria, new { sku = "000009", amount = "260" }, "product", product, new { amount = "250" }),
                Line(b.Tenant, b.Branch2, town, today, "cash.shift_closed", maria, new { number = "S-3", counted = "980", overShort = "-20" }, "cash_session"),
                Line(b.Tenant, b.Branch2, town, today, "cash.shift_closed", ana, new { number = "S-4", counted = "500", overShort = "0" }, "cash_session"),
                Line(b.Tenant, b.Branch2, town, today, "jobs.unit_settled", ana, new { number = "J-1" }, "job_order"));
            db.Sales.Add(new CloudSaleRecord { Id = Guid.CreateVersion7(), TenantId = b.Tenant, BranchId = b.Main, DeviceId = b.Device, UserId = ana, Number = "000013", OccurredAt = today, Total = 75, LineCount = 2 });
            await db.SaveChangesAsync();
        }

        var all = Text(await b.Client.GetStringAsync("/logs"));
        all.ShouldContain("Voided a sale of ₱150.50");
        all.ShouldContain("000012 · “Wrong <item>” · approved by Maria");
        (await b.Client.GetStringAsync("/logs")).ShouldContain("Wrong &lt;item&gt;");
        all.ShouldContain("Price of Rice 5 kg");
        all.ShouldContain("₱250.00 to ₱260.00");
        all.ShouldContain("short by ₱20.00");
        all.ShouldContain("Sale ₱75.00");
        all.ShouldContain("Jobs: unit settled");
        all.ShouldContain("Counter 1: only sales show here until the app is updated to 0.40.0"); // it runs 0.34.0

        var one = Text(await b.Client.GetStringAsync($"/logs?device={town}"));
        one.ShouldContain("Closed the shift");
        one.ShouldNotContain("Voided a sale");
        one.ShouldNotContain("until the app is updated");
        Text(await b.Client.GetStringAsync($"/logs?store={b.Main}")).ShouldNotContain("Closed the shift");
        var who = Text(await b.Client.GetStringAsync($"/logs?who={maria}"));
        who.ShouldContain("Price of Rice 5 kg");
        who.ShouldNotContain("Sale ₱75.00");
        var cash = Text(await b.Client.GetStringAsync("/logs?kind=cash"));
        cash.ShouldContain("cash is exact");
        cash.ShouldNotContain("Signed in");
        var look = Text(await b.Client.GetStringAsync("/logs?look=1"));
        look.ShouldContain("short by ₱20.00");
        look.ShouldNotContain("cash is exact");
        look.ShouldNotContain("Sale ₱75.00");
        Text(await b.Client.GetStringAsync("/logs?period=yesterday")).ShouldContain("Nothing in this period.");
        (await b.Client.GetStringAsync("/logs?period=x&device=1&who=2&kind=3&look=4&page=99999999999")).ShouldContain("Logs");

        // Another owner sees none of it, also with the counter's address.
        var other = await SignedInAsync();
        Text(await other.Client.GetStringAsync($"/logs?device={town}")).ShouldNotContain("Closed the shift");
    }

    [Fact]
    public async Task Owner_opens_the_logs_of_any_older_day()
    {
        var b = await SignedInAsync();
        var old = new DateTimeOffset(2025, 3, 4, 16, 30, 0, TimeSpan.Zero); // March 5, 12:30 AM in Manila
        await using (var db = factory.OpenAll())
        {
            db.DeviceLog.AddRange(
                Line(b.Tenant, b.Main, b.Device, old, "expense.recorded", null, new { number = "E-1", amount = "11" }),
                Line(b.Tenant, b.Main, b.Device, old.AddHours(-1), "expense.recorded", null, new { number = "E-2", amount = "22" }));
            await db.SaveChangesAsync();
        }

        var page = Text(await b.Client.GetStringAsync($"/logs?day=2025-03-05&device={b.Device}"));
        page.ShouldContain("Recorded an expense of ₱11.00");
        page.ShouldNotContain("₱22.00");
        page.ShouldContain("Wednesday, Mar 5, 2025");
        page.ShouldContain($"logs?day=2025-03-05&device={b.Device}&kind=cash"); // the other choices keep the day
        page.ShouldContain("logs?period=today");
        Text(await b.Client.GetStringAsync("/logs?day=2025-03-04")).ShouldContain("₱22.00");
        Text(await b.Client.GetStringAsync("/logs?day=2025-03-06")).ShouldContain("Nothing on Mar 6, 2025.");
        Text(await b.Client.GetStringAsync("/logs?day=0002-03-06")).ShouldContain("Nothing in this period.");
    }

    [Fact]
    public async Task Long_logs_go_by_pages()
    {
        var b = await SignedInAsync();
        var now = DateTimeOffset.UtcNow;
        await using (var db = factory.OpenAll())
        {
            for (var i = 0; i < 130; i++)
            {
                db.DeviceLog.Add(Line(b.Tenant, b.Main, b.Device, now, "expense.recorded", null, new { number = $"E-{i:000}", amount = "10" }));
            }

            await db.SaveChangesAsync();
        }

        var first = await b.Client.GetStringAsync("/logs?kind=cash");
        var second = await b.Client.GetStringAsync("/logs?kind=cash&page=2");
        Count(first).ShouldBe(100);
        Count(second).ShouldBe(30);
        first.ShouldContain("page=2");
        second.ShouldNotContain("page=3");
        second.ShouldContain("Newer<");

        static int Count(string page) => page.Split("Recorded an expense").Length - 1;
    }
}
