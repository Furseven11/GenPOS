using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>The profit page (docs/SPRINT-24.md): every part adds up to the total, and sales without a cost are pointed out, never changed.</summary>
[Collection(PortalCollection.Name)]
public sealed class PortalProfitTests(PortalFactory factory)
{
    private sealed record Line(Guid Product, decimal Net, decimal Vat, decimal Cost, decimal Quantity = 1, string Sku = "X", string Name = "Item");

    private sealed class Shop(CloudDbContext db, Tenant tenant, DateTimeOffset at)
    {
        public Guid Id => tenant.Id;

        public Branch Branch(string code, string name)
        {
            var b = new Branch(Guid.CreateVersion7(), Id, code, name, null, at);
            db.Add(b);
            return b;
        }

        public Guid Counter(Branch branch, string name)
        {
            var d = new Device(Guid.CreateVersion7(), branch, name, DevicePlatform.Android, "0.34.0", at);
            db.Add(d);
            return d.Id;
        }

        public Guid Product(string type, string areas)
        {
            var id = Guid.CreateVersion7();
            db.MasterRecords.Add(new CloudMasterRecord
            {
                TenantId = Id, Kind = "product", Id = id, RowVersion = 1, Payload = JsonSerializer.Serialize(new { type, areas }), UpdatedAt = at, Origin = "device",
            });
            return id;
        }

        public Guid Sale(Branch branch, Guid device, string type, string? code, decimal commission, bool voided, params Line[] lines)
        {
            var id = Guid.CreateVersion7();
            db.Sales.Add(new CloudSaleRecord
            {
                Id = id, TenantId = Id, BranchId = branch.Id, DeviceId = device, Number = "P-" + id.ToString("N")[^8..], OccurredAt = at, Total = lines.Sum(l => l.Net),
                Vat = lines.Sum(l => l.Vat), CostTotal = lines.Sum(l => l.Cost), LineCount = lines.Length, InboxEventId = Guid.CreateVersion7(), OrderType = type,
                OrderCode = code, ChannelCommission = commission, VoidedAt = voided ? at : null,
            });
            db.SaleLines.AddRange(lines.Select((l, i) => new CloudSaleLineRecord
            {
                TenantId = Id, SaleId = id, LineNumber = i + 1, ProductId = l.Product, Sku = l.Sku, Name = l.Name, Quantity = l.Quantity, Net = l.Net, Vat = l.Vat, Cost = l.Cost,
            }));
            return id;
        }

        public void Return(Branch branch, Guid device, Guid sale, Line l)
        {
            var id = Guid.CreateVersion7();
            db.SaleReturns.Add(new CloudSaleReturnRecord
            {
                Id = id, TenantId = Id, BranchId = branch.Id, DeviceId = device, SaleId = sale, Number = "R-" + id.ToString("N")[^8..], Total = l.Net, Vat = l.Vat,
                CostTotal = l.Cost, OccurredAt = at,
            });
            db.SaleReturnLines.Add(new CloudSaleReturnLineRecord
            {
                TenantId = Id, ReturnId = id, LineNumber = 1, ProductId = l.Product, Sku = l.Sku, Quantity = l.Quantity, Net = l.Net, Vat = l.Vat, Cost = l.Cost,
            });
        }

        public void Service(Branch branch, Guid device, decimal fee, decimal commission, bool voided = false) => db.Services.Add(new CloudServiceRecord
        {
            Id = Guid.CreateVersion7(), TenantId = Id, BranchId = branch.Id, DeviceId = device, Number = "E-1", Kind = "Load", ProviderName = "Globe", Amount = 500,
            Fee = fee, Commission = commission, OccurredAt = at, VoidedAt = voided ? at : null,
        });

        public void Expense(Branch branch, Guid device, decimal amount, bool voided = false) => db.Expenses.Add(new CloudExpenseRecord
        {
            Id = Guid.CreateVersion7(), TenantId = Id, BranchId = branch.Id, DeviceId = device, Number = "X-" + Guid.NewGuid().ToString("N")[..8], SpentOn = Day(at),
            CategoryName = "Rent", Amount = amount, PaidFrom = "Drawer", OccurredAt = at, VoidedAt = voided ? at : null,
        });
    }

    private static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, PortalPeriod.Zone(null)).DateTime);

    private async Task<Guid> SeedAsync(Action<CloudDbContext, Shop> fill, DateTimeOffset? at = null)
    {
        await using var db = factory.OpenAll();
        var code = "P" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var tenant = new Tenant(Guid.CreateVersion7(), code, "Shop " + code, DateTimeOffset.UtcNow);
        db.Add(tenant);
        fill(db, new Shop(db, tenant, at ?? DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        return tenant.Id;
    }

    private async Task<Guid> TenantOfAsync(string email)
    {
        await using var scope = factory.Scope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<UniversalPOS.Infrastructure.Postgres.Portal.PortalUser>>();
        return (await users.FindByEmailAsync(email))!.TenantId!.Value;
    }

    private async Task<PortalProfitView> ViewAsync(Guid tenant, Guid? store = null, PortalPeriodKind kind = PortalPeriodKind.Today)
    {
        await using var scope = factory.Scope(tenant);
        return await scope.ServiceProvider.GetRequiredService<PortalProfitHandler>().GetAsync(new PortalActor(Guid.NewGuid(), tenant), store, kind);
    }

    [Fact]
    public async Task Businesses_branches_and_counters_each_add_up_to_the_total()
    {
        Guid main = default, cafe = default, one = default, two = default, tablet = default, idle = default, blocked = default;
        var mine = await SeedAsync((db, shop) =>
        {
            var (b1, b2) = (shop.Branch("MAIN", "Main"), shop.Branch("CAFE", "Café branch"));
            (main, cafe) = (b1.Id, b2.Id);
            (one, two, tablet, idle) = (shop.Counter(b1, "Counter 1"), shop.Counter(b1, "Counter 2"), shop.Counter(b2, "Tablet"), shop.Counter(b2, "Spare"));
            blocked = shop.Counter(b1, "Old");
            var credential = new DeviceCredential(Guid.CreateVersion7(), blocked, shop.Id, main, "key", "ES256", DateTimeOffset.UtcNow);
            credential.Revoke("lost", DateTimeOffset.UtcNow);
            db.Add(credential); // blocked and without sales: not listed
            var rice = shop.Product("Stock", "Store, Carinderia");
            var phone = shop.Product("Stock", "Gadgets");
            var both = shop.Product("Stock", "Store, Gadgets");
            var latte = shop.Product("Menu", "FastFood");
            var fee = shop.Product("Service", "Store");

            var goods = shop.Sale(b1, one, "None", null, 0, false, new Line(rice, 112, 12, 60), new Line(phone, 8000, 0, 7000), new Line(both, 50, 0, 20));
            shop.Return(b1, two, goods, new Line(rice, 56, 6, 30)); // given back at the other counter
            shop.Sale(b1, one, "DineIn", null, 0, false, new Line(rice, 40, 0, 10));
            shop.Sale(b1, one, "None", null, 0, true, new Line(rice, 999, 0, 1)); // voided
            shop.Sale(b1, two, "None", null, 0, false, new Line(fee, 15, 0, 0, Sku: ServiceHandler.FeeSku));
            shop.Service(b1, two, 15, 4);
            shop.Service(b1, two, 99, 77, voided: true);
            shop.Sale(b2, tablet, "Delivery", "A1", 30, false, new Line(latte, 150, 0, 45));
            shop.Expense(b1, one, 100);
            shop.Expense(b1, one, 5000, voided: true);
            shop.Expense(b2, tablet, 25);
        });
        await SeedAsync((_, shop) =>
        {
            var b = shop.Branch("MAIN", "Other");
            shop.Sale(b, shop.Counter(b, "Theirs"), "None", null, 0, false, new Line(shop.Product("Stock", "Store"), 77777, 0, 1));
        });

        var v = await ViewAsync(mine);
        (v.Total.Income, v.Total.Costs, v.Total.Gross).ShouldBe((8309m, 7135m, 1174m));
        (v.Expenses, v.AfterExpenses).ShouldBe((125m, 1049m));
        v.NoCost.ShouldBeEmpty(); // a service fee has no cost, and that is right

        v.Businesses.Select(b => (b.Business, b.Sum.Gross)).ShouldBe([
            (PortalProfitBusiness.Gadgets, 1000m), (PortalProfitBusiness.FastFood, 75m), (PortalProfitBusiness.Store, 50m),
            (PortalProfitBusiness.Carinderia, 30m), (PortalProfitBusiness.EWallet, 19m)]);
        v.Branches.Select(b => (b.Branch.Id, b.Sum.Gross, b.AfterExpenses)).ShouldBe([(main, 1099m, 999m), (cafe, 75m, 50m)]);
        v.Counters.Select(c => (c.DeviceId, c.Sum.Gross)).ShouldBe([(one, 1100m), (tablet, 75m), (idle, 0m), (two, -1m)]);
        foreach (var sum in new[] { v.Businesses.Select(b => b.Sum), v.Branches.Select(b => b.Sum), v.Counters.Select(c => c.Sum) })
        {
            sum.Aggregate(PortalProfitSum.Zero, (a, b) => a + b).ShouldBe(v.Total);
        }

        var branch = await ViewAsync(mine, cafe);
        (branch.Total.Gross, branch.AfterExpenses).ShouldBe((75m, 50m));
        branch.Counters.Select(c => c.DeviceId).ShouldBe([tablet, idle]);

        // It agrees with Profit & payments, which leaves the load commission out.
        await using var scope = factory.Scope(mine);
        var report = await scope.ServiceProvider.GetRequiredService<PortalReportsHandler>()
            .GetAsync(new PortalActor(Guid.NewGuid(), mine), null, PortalPeriodKind.Today, PortalReportTab.Money);
        report.Profit!.GrossProfit.ShouldBe(v.Total.Gross - 4m);
    }

    [Fact]
    public async Task Sales_without_a_cost_are_pointed_out_with_an_estimate_and_stay_as_recorded()
    {
        Guid rice = default, dish = default, ice = default, unknown = default;
        var mine = await SeedAsync((db, shop) =>
        {
            var b = shop.Branch("MAIN", "Main");
            var (old, good) = (shop.Counter(b, "Z108"), shop.Counter(b, "Laptop"));
            (rice, dish, ice, unknown) = (shop.Product("Stock", "Store"), shop.Product("Menu", "Carinderia"), shop.Product("NonStock", "Store"), shop.Product("Stock", "Store"));
            var free = shop.Product("Stock", "Store");
            db.StockBalances.Add(new CloudStockBalanceRecord { TenantId = shop.Id, BranchId = b.Id, ProductId = rice, OnHand = 5, AverageCost = 40, MovementCount = 1 });
            shop.Sale(b, good, "None", null, 0, false, new Line(rice, 100, 0, 80, 2, Name: "Rice"));
            var bare = shop.Sale(b, old, "None", null, 0, false, new Line(rice, 168, 18, 0, 3, Name: "Rice"), new Line(ice, 5, 0, 0, Name: "Ice"),
                new Line(unknown, 20, 0, 0, Name: "Soap"), new Line(free, 0, 0, 0, Name: "Free sample"));
            shop.Return(b, old, bare, new Line(rice, 56, 6, 0, 1));
            shop.Sale(b, old, "DineIn", null, 0, false, new Line(dish, 60, 0, 0, Name: "Adobo"));
        });

        var v = await ViewAsync(mine);
        v.NoCost.Select(i => (i.ProductId, i.Reason, i.Quantity, i.Sales, i.EstimatedCost)).ShouldBe([
            (rice, NoCostReason.NeverReceived, 2m, 100m, 80m), (dish, NoCostReason.NoRecipe, 1m, 60m, null), (unknown, NoCostReason.NeverReceived, 1m, 20m, null),
            (ice, NoCostReason.NotCounted, 1m, 5m, null)]);
        v.Total.NoCost.ShouldBe(185m);
        (v.Total.Costs, v.Total.Gross).ShouldBe((80m, 205m)); // the estimate is not taken off
        v.Counters.Select(c => (c.Name, c.Sum.NoCost)).ShouldBe([("Z108", 185m), ("Laptop", 0m)]);
        v.Businesses.Single(b => b.Business == PortalProfitBusiness.Carinderia).Sum.NoCost.ShouldBe(60m);

        await using var db = factory.OpenAll();
        (await db.SaleLines.CountAsync(l => l.TenantId == mine && l.Cost == 0)).ShouldBe(5);
    }

    [Fact]
    public async Task Last_month_lists_every_day_and_sales_without_items_are_not_lost()
    {
        var zone = PortalPeriod.Zone(null);
        var last = PortalPeriod.For(PortalPeriodKind.LastMonth, DateTimeOffset.UtcNow, zone);
        var mine = await SeedAsync((db, shop) =>
        {
            var b = shop.Branch("MAIN", "Main");
            var d = shop.Counter(b, "Counter 1");
            shop.Expense(b, d, 10);
            shop.Sale(b, d, "None", null, 0, false);
            db.Sales.Local.Single().Total = 90; // its items never came
        }, last.From.AddMinutes(1)); // just past midnight in Manila, still the day before in UTC

        var v = await ViewAsync(mine, kind: PortalPeriodKind.LastMonth);
        v.Days.Count.ShouldBe((int)(last.To - last.From).TotalDays);
        var first = v.Days[^1];
        (first.Day, first.Sum.Gross, first.AfterExpenses).ShouldBe((Day(last.From), 90m, 80m));
        v.Days.SkipLast(1).ShouldAllBe(d => d.Sum.IsEmpty && d.Expenses == 0);
        v.Businesses[^1].ShouldBe(new PortalBusinessProfit(PortalProfitBusiness.Unsorted, new PortalProfitSum(90, 0, 0, 0)));
        (await ViewAsync(mine)).Total.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public async Task The_page_warns_about_missing_costs_and_offers_last_month()
    {
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var tenant = await TenantOfAsync(email);
        await using (var db = factory.OpenAll())
        {
            var shop = new Shop(db, await db.Tenants.SingleAsync(t => t.Id == tenant), DateTimeOffset.UtcNow);
            var b = shop.Branch("PROFIT", "Profit branch");
            shop.Sale(b, shop.Counter(b, "Z108 counter"), "None", null, 0, false, new Line(shop.Product("Stock", "Store"), 1234, 0, 0, Name: "Rice <b>sack</b>"));
            await db.SaveChangesAsync();
        }

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"), new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        await PortalSetupTests.PostAsync(client, "/login/code", await client.GetStringAsync("/login/code"), new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) });

        var page = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/profit"));
        page.ShouldContain("The real profit is lower than shown.");
        page.ShouldContain("Z108 counter");
        page.ShouldContain("1,234.00");
        page.ShouldContain("profit?period=lastmonth");
        (await client.GetStringAsync("/profit")).ShouldNotContain("<b>sack</b>");
        (await client.GetStringAsync("/profit?period=lastmonth")).ShouldContain("Day by day");
        (await client.GetStringAsync("/")).ShouldNotContain("lastmonth"); // the other pages keep their four periods
    }

    [Theory]
    [InlineData(PortalSaleKind.Goods, BusinessArea.Gadgets, BusinessArea.Store, BusinessArea.Gadgets)]
    [InlineData(PortalSaleKind.Goods, BusinessArea.Store, BusinessArea.Gadgets, BusinessArea.Store)]
    [InlineData(PortalSaleKind.Goods, BusinessArea.Store | BusinessArea.Gadgets, BusinessArea.Gadgets, BusinessArea.Gadgets)]
    [InlineData(PortalSaleKind.Goods, BusinessArea.Store | BusinessArea.Gadgets, BusinessArea.Store | BusinessArea.Gadgets, BusinessArea.Store)]
    [InlineData(PortalSaleKind.Goods, BusinessArea.Carinderia, BusinessArea.Carinderia, BusinessArea.Store)]
    [InlineData(PortalSaleKind.Carinderia, BusinessArea.Store, BusinessArea.Store, BusinessArea.Carinderia)]
    [InlineData(PortalSaleKind.FastFood, BusinessArea.Store, BusinessArea.Store, BusinessArea.FastFood)]
    public void A_line_counts_under_one_business(PortalSaleKind kind, BusinessArea active, BusinessArea product, BusinessArea expected) =>
        PortalBusinesses.One(kind, active, product).ShouldBe(expected);
}
