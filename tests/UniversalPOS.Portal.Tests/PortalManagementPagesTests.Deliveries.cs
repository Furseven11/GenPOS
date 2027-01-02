using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>The Delivery report through the real pages and its file (docs/SPRINT-54.md). Where the rows come from: DeviceToCloudTests.Deliveries.</summary>
public sealed partial class PortalManagementPagesTests
{
    private async Task<Guid> DeliveryAsync(Business b, Guid branch, string number, string? supplier, string? reference, int daysAgo, decimal? paid, bool portal,
        (string Name, string Unit, decimal Entered, decimal Base, decimal Cost, int? ExpiresIn)[] items, BusinessArea area = BusinessArea.Store, bool cancelled = false)
    {
        await using var db = factory.OpenAll();
        var (id, at) = (Guid.CreateVersion7(), DateTimeOffset.UtcNow.AddDays(-daysAgo).AddMinutes(-5));
        var total = 0m;
        var seq = DateTime.UtcNow.Ticks;
        foreach (var i in items)
        {
            var (product, move) = (Guid.CreateVersion7(), Guid.CreateVersion7());
            db.Products.Add(new CloudProductRecord { Id = product, TenantId = b.Tenant, Sku = "D" + product.ToString("N")[20..], Name = i.Name, Type = "Stock", BaseUnitId = SeedIds.For(b.Tenant, "unit:PC"), IsActive = true, RowVersion = 1 });
            db.StockMovements.Add(new CloudStockMovementRecord
            {
                Id = move, TenantId = b.Tenant, BranchId = branch, ProductId = product, Type = "Receipt", QuantityDelta = i.Base, QuantityEntered = i.Entered, UnitId = SeedIds.For(b.Tenant, "unit:" + i.Unit),
                UnitCost = i.Cost, OccurredAt = at, DeviceId = portal ? null : b.Device, Area = area, DocumentId = id, Seq = ++seq,
            });
            total += i.Base * i.Cost;
            if (i.ExpiresIn is { } days)
            {
                db.StockExpiries.Add(new CloudStockExpiryRecord
                {
                    Id = Guid.CreateVersion7(), TenantId = b.Tenant, BranchId = branch, ProductId = product, Area = area, ExpiresOn = DateOnly.FromDateTime(at.UtcDateTime).AddDays(days), Quantity = i.Base,
                    DocumentId = id, MovementId = move, CreatedAt = at, Seq = seq,
                });
            }
        }

        db.Deliveries.Add(new CloudDeliveryRecord
        {
            Id = id, TenantId = b.Tenant, BranchId = branch, DeviceId = portal ? null : b.Device, Number = number, Supplier = supplier, SupplierId = supplier is null ? null : Guid.CreateVersion7(), Reference = reference,
            Area = area, ReceivedAt = at, CancelledAt = cancelled ? at.AddMinutes(1) : null, Total = total, Items = items.Length, Owed = cancelled ? 0 : paid is { } p ? total - p : null,
            DueDate = paid < total ? DateOnly.FromDateTime(at.UtcDateTime).AddDays(30) : null, Seq = ++seq,
        });
        await db.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task The_delivery_report_shows_what_came_in_from_whom_and_what_is_still_to_pay()
    {
        var b = await SignedInAsync();
        var agri = await DeliveryAsync(b, b.Main, "WEB-000012", "Agri Trading", "DR 10452", 1, 0, true, [("Hog feeds", "SACK", 20, 1000, 39m, 170), ("Chicken feeds", "SACK", 30, 1500, 17.8m, 140)]);
        await DeliveryAsync(b, b.Main, "DLV-000123", "Metro Grocery", "SI 88213", 3, 18_240, false, [("Coke 1.5 L", "PC", 144, 144, 62.5m, 100), ("Pancit canton", "PC", 480, 480, 19.25m, 230)]);
        var rice = await DeliveryAsync(b, b.Branch2, "DLV-000041", "Golden Rice Mill", "DR 2291", 6, 60_000, false, [("Jasmine rice", "SACK", 40, 2000, 47.2m, null), ("Cooking oil 1 L", "PC", 48, 48, 95m, 260)]);
        await DeliveryAsync(b, b.Main, "DLV-000119", null, null, 8, null, false, [("Eggs", "PC", 300, 300, 7.2m, null)]);
        await DeliveryAsync(b, b.Main, "DLV-000118", "Agri Trading", "DR 1", 9, 0, false, [("Cancelled corn", "KG", 1, 1, 9999m, null)], cancelled: true);

        static string Day(int ago) => DateTime.UtcNow.AddHours(8).AddDays(-ago).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var dates = $"from={Day(20)}&to={Day(0)}";
        var html = await b.Client.GetStringAsync("/deliveries?" + dates);
        await SaveAsync("deliveries", await b.Client.GetStringAsync($"/deliveries?{dates}&service=store"));
        await SaveAsync("delivery", await b.Client.GetStringAsync($"/deliveries/{rice}?service=store"));
        var page = Text(html);
        page.ShouldMatch("Total cost</div>\\s*<div class=\"kpi-value\">₱185,060.00"); // 65,700 + 18,240 + 98,960 + 2,160
        page.ShouldMatch("Still to pay</div>\\s*<div class=\"kpi-value\">₱104,660.00</div>\\s*<div class=\"kpi-note\">2 deliveries");
        page.ShouldContain("1 paid in full");
        page.ShouldNotContain("DLV-000118");
        page.ShouldContain("Owner portal");
        page.ShouldContain("Not recorded");
        Regex.Matches(page, "<tr data-row=").Count.ShouldBe(4);

        async Task<int> RowsAsync(string query) => Regex.Matches(await b.Client.GetStringAsync($"/deliveries?{dates}&{query}"), "<tr data-row=").Count;
        (await RowsAsync("supplier=Golden%20Rice%20Mill")).ShouldBe(1);
        (await RowsAsync("show=topay")).ShouldBe(2);
        (await RowsAsync("show=paid")).ShouldBe(1);
        (await RowsAsync("q=feeds")).ShouldBe(1);
        (await RowsAsync("store=" + b.Main)).ShouldBe(3);
        (await RowsAsync("service=food")).ShouldBe(0);

        // One delivery, its file, and nobody else.
        page = Text(await b.Client.GetStringAsync($"/deliveries/{rice}"));
        page.ShouldContain("40 SACK");
        page.ShouldContain("₱2,360.00"); // what one sack cost
        page.ShouldContain("₱60,000.00");
        page.ShouldContain("₱38,960.00");
        page.ShouldMatch($"suppliers/[0-9a-f-]{{36}}\\?paystore={b.Branch2}#owed");
        Text(await b.Client.GetStringAsync($"/deliveries/{agri}")).ShouldContain($"stock/changes/{agri}");
        var file = await b.Client.GetStringAsync($"/deliveries.csv?{dates}&q=rice");
        file.ShouldContain(",Jasmine rice,");
        file.ShouldContain("40,SACK,,2360.00,94400.00,98960.00,38960.00");
        file.ShouldNotContain("Hog feeds");
        var other = await SignedInAsync();
        (await other.Client.GetStringAsync("/deliveries?" + dates)).ShouldContain("No deliveries in these dates.");
        Text(await other.Client.GetStringAsync($"/deliveries/{rice}")).ShouldContain("Delivery not found");
        (await b.Client.GetAsync("/deliveries?from=abc&to=2026-99-99&page=zz&show=what&store=1")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await factory.CreateClient(new() { AllowAutoRedirect = false }).GetAsync("/deliveries.csv")).StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }
}
