using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>The Inventory value report through the real page and its file (docs/SPRINT-52.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    /// <summary>Items with a month of stock changes: what was there before, then what came in, was sold, left and was corrected by a count.</summary>
    private async Task StockAsync(Business b, Guid branch, params (string Sku, string Name, decimal Cost, decimal Before, decimal Add, decimal Sold, decimal Out, decimal? Variance)[] items)
    {
        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        var counted = new List<Guid>();
        var seq = 1_000L;
        foreach (var i in items)
        {
            var id = Guid.CreateVersion7();
            db.Products.Add(new CloudProductRecord { Id = id, TenantId = b.Tenant, Sku = i.Sku, Name = i.Name, Type = "Stock", BaseUnitId = SeedIds.For(b.Tenant, "unit:PC"), IsActive = true, RowVersion = 1 });
            db.MasterRecords.Add(new CloudMasterRecord
            {
                TenantId = b.Tenant, Kind = "product", Id = id, RowVersion = 1, UpdatedAt = now, Origin = "device",
                Payload = JsonSerializer.Serialize(new { id, tenantId = b.Tenant, sku = i.Sku, name = i.Name, type = "Stock", isActive = true, areas = "Store" }, Web),
            });
            void Move(string type, decimal quantity, DateTimeOffset at)
            {
                if (quantity != 0)
                {
                    db.StockMovements.Add(new CloudStockMovementRecord
                    {
                        Id = Guid.CreateVersion7(), TenantId = b.Tenant, BranchId = branch, ProductId = id, Type = type, QuantityDelta = quantity, UnitCost = type == "Opening" ? i.Cost / 2 : i.Cost, OccurredAt = at,
                        DeviceId = b.Device, Area = BusinessArea.Store, Seq = ++seq,
                    });
                }
            }

            Move("Opening", i.Before, now.AddDays(-70));
            Move("Receipt", i.Add, now.AddMinutes(-9));
            Move("Sale", -i.Sold, now.AddMinutes(-8));
            Move("AdjustmentOut", i.Out, now.AddMinutes(-7));
            Move("CountVariance", i.Variance ?? 0, now.AddMinutes(-6));
            if (i.Variance is not null)
            {
                counted.Add(id);
            }

            db.StockBalances.Add(new CloudStockBalanceRecord
            {
                TenantId = b.Tenant, BranchId = branch, ProductId = id, Area = BusinessArea.Store, OnHand = i.Before + i.Add - i.Sold + i.Out + (i.Variance ?? 0), AverageCost = i.Cost, MovementCount = 1,
            });
        }

        var sheet = Guid.CreateVersion7();
        db.SyncInbox.Add(new CloudInboxRecord
        {
            Id = Guid.CreateVersion7(), EventId = Guid.CreateVersion7(), TenantId = b.Tenant, BranchId = branch, SourceDeviceId = b.Device, EventType = "inventory.document.posted",
            AggregateType = "stock_document", AggregateId = sheet, SchemaVersion = 1, OccurredAt = now.AddMinutes(-6), ReceivedAt = now.AddMinutes(-5), ProcessingStatus = "processed",
            Payload = JsonSerializer.Serialize(new { id = sheet, type = "Count", area = "Store", counted }, Web),
        });
        await db.SaveChangesAsync();
    }

    /// <summary>The figures of one item, without the tags: status, beginning, add, sold, out/return, ending, actual, variance, cost, value.</summary>
    private static string[] Figures(string page, string name)
    {
        var row = Regex.Match(page, $"<tr>\\s*<td class=\"inv-name\"><strong>{Regex.Escape(name)}</strong>.*?</tr>", RegexOptions.Singleline).Value;
        return Regex.Matches(row, "<td.*?</td>", RegexOptions.Singleline).Skip(1).Select(m => Regex.Replace(m.Value, "<[^>]+>", string.Empty).Trim()).ToArray();
    }

    [Fact]
    public async Task Inventory_value_shows_each_items_way_from_beginning_to_ending_and_its_worth()
    {
        var b = await SignedInAsync();
        await StockAsync(b, b.Main,
            ("RICE-25", "Jasmine rice 25 kg", 1_180m, 14, 20, 23, -1, 0),
            ("COKE-15", "Coke 1.5 L", 62.5m, 48, 72, 81, 2, -3),
            ("SARD-01", "Sardines 155 g", 21.25m, 120, 100, 96, 0, 2),
            ("NOOD-01", "Pancit canton", 0m, 60, 0, 22, 0, null),
            ("EGG-01", "Eggs", 7.2m, 30, 150, 180, 0, null),
            ("SOAP-01", "Bar soap", 18m, 40, 0, 0, 0, null));
        await StockAsync(b, b.Branch2, ("OIL-01", "Cooking oil 1 L", 95m, 10, 12, 9, 0, null));

        static string Day(int ago) => DateTime.UtcNow.AddHours(8).AddDays(-ago).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var dates = $"from={Day(20)}&to={Day(0)}"; // not "this month", so that the test also passes in the first minutes of one
        var page = Text(await b.Client.GetStringAsync("/inventory?" + dates));
        await SaveAsync("inventory", await b.Client.GetStringAsync("/inventory?period=month&service=store"));
        await SaveAsync("inventory-all", await b.Client.GetStringAsync("/inventory"));
        Figures(page, "Coke 1.5 L").ShouldBe(["—", "48", "72", "81", "+2", "41", "38", "-3", "₱62.50", "₱2,375.00"]);
        Figures(page, "Jasmine rice 25 kg").ShouldBe(["—", "14", "20", "23", "-1", "10", "10", "0", "₱1,180.00", "₱11,800.00"]);
        Figures(page, "Pancit canton").ShouldBe(["—", "60", "0", "22", "—", "38", "—", "—", "No cost", "₱0.00"]);
        Figures(page, "Eggs")[0].ShouldBe("Out of stock");
        Figures(page, "Cooking oil 1 L")[^1].ShouldBe("₱1,235.00");
        page.ShouldMatch("Stock value</div>\\s*<div class=\"kpi-value\">₱18,807.50"); // 11,800 + 2,375 + 2,677.50 + 720 + 1,235

        // One branch, one kind of row, and a month in which nothing happened yet.
        page = Text(await b.Client.GetStringAsync($"/inventory?{dates}&store={b.Branch2}"));
        (Figures(page, "Cooking oil 1 L").Length, Figures(page, "Eggs").Length).ShouldBe((10, 10)); // listed everywhere, with nothing here
        Figures(page, "Eggs")[5].ShouldBe("0");
        page = Text(await b.Client.GetStringAsync($"/inventory?{dates}&show=counted"));
        (Figures(page, "Sardines 155 g").Length, Figures(page, "Eggs").Length).ShouldBe((10, 0));
        Figures(Text(await b.Client.GetStringAsync($"/inventory?from={Day(40)}&to={Day(40)}")), "Coke 1.5 L")
            .ShouldBe(["—", "48", "0", "0", "—", "48", "—", "—", "₱31.25", "₱1,500.00"]); // what it cost then

        // The file has the same rows; nobody else sees them, and a cut address still opens the page.
        var file = await b.Client.GetStringAsync($"/inventory.csv?{dates}&q=coke");
        file.ShouldContain("Coke 1.5 L,COKE-15,PC,,48,72,81,2,41,38,-3,62.5,2375.00");
        file.ShouldNotContain("Sardines");
        var other = await SignedInAsync();
        Text(await other.Client.GetStringAsync("/inventory")).ShouldNotContain("Coke 1.5 L");
        (await b.Client.GetAsync("/inventory?from=abc&to=2026-99-99&page=zz&show=what&store=1")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await factory.CreateClient(new() { AllowAutoRedirect = false }).GetAsync("/inventory.csv")).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Inventory_value_of_a_service_has_its_own_stock_only()
    {
        var b = await SignedInAsync();
        await AddCokeAsync(b); // 40 in the Store at 15.00, also used in the Carinderia
        var store = Text(await b.Client.GetStringAsync("/inventory?service=store"));
        Figures(store, "Coke 290 ml").ShouldBe(["—", "0", "40", "0", "—", "40", "—", "—", "₱15.00", "₱600.00"]);
        store.ShouldMatch("href=\"inventory\\?service=store\"[^>]*aria-current=\"page\"");
        Figures(Text(await b.Client.GetStringAsync("/inventory?service=food")), "Coke 290 ml")[0].ShouldBe("Out of stock");
        Text(await b.Client.GetStringAsync("/inventory?service=fastfood")).ShouldNotContain("Coke 290 ml");
        Text(await b.Client.GetStringAsync("/reports?tab=stock")).ShouldContain("Inventory value");
    }
}
