using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

[Collection(PortalCollection.Name)]
public sealed class PortalReportsTests(PortalFactory factory)
{
    private sealed record Shop(Guid TenantId, Guid StoreId, Guid DeviceId, Guid ProductId, Guid CustomerId);

    /// <summary>A business with one of every report record. <paramref name="size"/> scales the amounts so two shops differ.</summary>
    private async Task<Shop> SeedAsync(decimal size = 1)
    {
        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        var code = "R" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var tenant = new Tenant(Guid.CreateVersion7(), code, "Shop " + code, now);
        var branch = new Branch(Guid.CreateVersion7(), tenant.Id, "MAIN", "Main store", null, now);
        var device = new Device(Guid.CreateVersion7(), branch, "Counter 1", DevicePlatform.Android, "0.21.1", now);
        db.AddRange(tenant, branch, device);
        var t = tenant.Id;
        var b = branch.Id;
        var unit = new CloudUnitRecord { Id = Guid.CreateVersion7(), TenantId = t, Code = "KG", Name = "Kilogram" };
        var product = new CloudProductRecord { Id = Guid.CreateVersion7(), TenantId = t, Sku = "000001", Name = "Rice", Type = "Stock", BaseUnitId = unit.Id, IsActive = true };
        var other = new CloudProductRecord { Id = Guid.CreateVersion7(), TenantId = t, Sku = "000002", Name = "Sugar", Type = "Stock", IsActive = true };
        db.AddRange(unit, product, other);
        db.StockMovements.AddRange(
            new CloudStockMovementRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, ProductId = product.Id, Type = "Receipt", QuantityDelta = 10, OccurredAt = now },
            new CloudStockMovementRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, ProductId = product.Id, Type = "Sale", QuantityDelta = -7, OccurredAt = now },
            new CloudStockMovementRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, ProductId = other.Id, Type = "Receipt", QuantityDelta = 50, OccurredAt = now });
        db.StockLevels.Add(new CloudStockLevelRecord { TenantId = t, BranchId = b, ProductId = product.Id, ReorderLevel = 5 });

        var sale = new CloudSaleRecord
        {
            Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, DeviceId = device.Id, Number = "S-1", OccurredAt = now.AddMinutes(-5),
            Gross = 1120 * size, Discounts = 120 * size, SpecialDiscounts = 100 * size, Total = 1000 * size, Vat = 100 * size, VatableSales = 900 * size,
            CostTotal = 600 * size, LineCount = 1, InboxEventId = Guid.CreateVersion7(), OrderType = "Delivery", ChannelName = "Foodpanda",
            ChannelCommission = 50 * size, GuestCount = 3,
        };
        var voided = new CloudSaleRecord
        {
            Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, DeviceId = device.Id, Number = "S-2", OccurredAt = now.AddMinutes(-4),
            Gross = 999, Total = 999, Vat = 0, CostTotal = 500, LineCount = 1, InboxEventId = Guid.CreateVersion7(), VoidedAt = now, VoidNumber = "V-1",
        };
        db.Sales.AddRange(sale, voided);
        db.SalePayments.AddRange(
            new CloudSalePaymentRecord { SaleId = sale.Id, LineNumber = 1, TenantId = t, BranchId = b, MethodCode = "CASH", MethodName = "Cash", Amount = 700 * size, OccurredAt = now },
            new CloudSalePaymentRecord { SaleId = sale.Id, LineNumber = 2, TenantId = t, BranchId = b, MethodCode = "GCASH", MethodName = "GCash", Amount = 300 * size, OccurredAt = now },
            new CloudSalePaymentRecord { SaleId = voided.Id, LineNumber = 1, TenantId = t, BranchId = b, MethodCode = "CASH", MethodName = "Cash", Amount = 999, OccurredAt = now });
        db.SaleReturns.Add(new CloudSaleReturnRecord
        {
            Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, DeviceId = device.Id, SaleId = sale.Id, Number = "R-1", Total = 100 * size,
            Vat = 10 * size, CostTotal = 60 * size, OccurredAt = now.AddMinutes(-3),
        });
        db.Expenses.AddRange(
            new CloudExpenseRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, DeviceId = device.Id, Number = "X-1", SpentOn = Today(), CategoryName = "Utilities", Amount = 40 * size, PaidFrom = "Drawer", OccurredAt = now },
            new CloudExpenseRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, DeviceId = device.Id, Number = "X-2", SpentOn = Today(), CategoryName = "Utilities", Amount = 999, PaidFrom = "Drawer", OccurredAt = now, VoidedAt = now });
        db.Services.AddRange(
            new CloudServiceRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, DeviceId = device.Id, Number = "E-1", Kind = "CashIn", ProviderName = "GCash", Amount = 500, Fee = 10, Commission = 2, OccurredAt = now },
            new CloudServiceRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, DeviceId = device.Id, Number = "E-2", Kind = "CashIn", ProviderName = "GCash", Amount = 9999, Fee = 99, OccurredAt = now, VoidedAt = now });
        db.ZReadings.Add(new CloudZReadingRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, DeviceId = device.Id, ZCounter = 7, BusinessDate = Today(), Net = 1000 * size, PresentGrandTotal = 5000, OccurredAt = now });

        var customer = new CloudCustomerRecord { Id = Guid.CreateVersion7(), TenantId = t, Code = "C001", Name = "Aling Nena", CreditLimit = 100, Status = "Active" };
        db.Customers.Add(customer);
        db.CustomerLedger.AddRange(
            new CloudCustomerLedgerRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, CustomerId = customer.Id, Type = "Charge", Amount = 300, DueDate = Today().AddDays(-45), OccurredAt = now.AddDays(-60) },
            new CloudCustomerLedgerRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, CustomerId = customer.Id, Type = "Charge", Amount = 200, DueDate = Today().AddDays(5), OccurredAt = now.AddDays(-10) },
            new CloudCustomerLedgerRecord { Id = Guid.CreateVersion7(), TenantId = t, BranchId = b, CustomerId = customer.Id, Type = "Payment", Amount = -250, OccurredAt = now.AddDays(-1) });
        await db.SaveChangesAsync();
        return new Shop(t, b, device.Id, product.Id, customer.Id);

        static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, PortalPeriod.Zone(null)).DateTime);
    }

    private async Task<PortalReportsView> ViewAsync(Shop shop, PortalReportTab tab, Guid? store = null)
    {
        await using var scope = factory.Scope(shop.TenantId);
        return await scope.ServiceProvider.GetRequiredService<PortalReportsHandler>()
            .GetAsync(new PortalActor(Guid.NewGuid(), shop.TenantId), store, PortalPeriodKind.Today, tab);
    }

    [Fact]
    public async Task Profit_payments_and_dashboard_use_only_completed_sales_of_this_business()
    {
        var mine = await SeedAsync();
        await SeedAsync(size: 7);

        var money = await ViewAsync(mine, PortalReportTab.Money);
        var p = money.Profit!;
        p.NetOfVat.ShouldBe(1000m - 100m - (100m - 10m)); // sales less VAT, returns less their VAT
        p.Cost.ShouldBe(600m - 60m);
        p.GrossProfit.ShouldBe(810m - 540m - 50m); // delivery commission comes off too
        p.Expenses.ShouldBe(40m);
        p.AfterExpenses.ShouldBe(220m - 40m);
        money.Payments.Select(x => (x.MethodName, x.Amount)).ShouldBe([("Cash", 700m), ("GCash", 300m)]);

        await using var scope = factory.Scope(mine.TenantId);
        var dashboard = await scope.ServiceProvider.GetRequiredService<PortalDashboardHandler>()
            .GetAsync(new PortalActor(Guid.NewGuid(), mine.TenantId), null, PortalPeriodKind.Today);
        dashboard.Profit.GrossProfit.ShouldBe(220m);
        dashboard.Payments.Sum(x => x.Amount).ShouldBe(1000m);
    }

    [Fact]
    public async Task Computers_and_gadgets_show_open_jobs_lenders_and_a_unit_sold_twice()
    {
        var mine = await SeedAsync();
        var other = await SeedAsync();
        var now = DateTimeOffset.UtcNow;
        var user = Guid.CreateVersion7();
        var job = new JobOrder(Guid.CreateVersion7(), mine.TenantId, mine.StoreId, mine.DeviceId, "CLM-1",
            new JobDetails(JobKind.Claim, "Ana", null, "RTX 4060", "A1", "No display", null), now.AddDays(-40));
        var opened = new JobEntry(Guid.CreateVersion7(), JobEntryType.SentToSupplier, mine.DeviceId, user, "Mara", now.AddDays(-39), null, "PC Supplier");
        job.Apply(opened);
        var owed = new Installment(Guid.CreateVersion7(), mine.TenantId, mine.StoreId, mine.DeviceId, Guid.CreateVersion7(), "S-1", "BPI", 6, "OK", new Money(9000m), "Ana", now);
        await using (var db = factory.OpenAll())
        {
            void Add(string kind, Guid id, object payload) => db.StoreEvents.Add(new CloudStoreEventRecord
            {
                Id = Guid.CreateVersion7(), TenantId = mine.TenantId, BranchId = mine.StoreId, Kind = kind, AggregateId = id, DeviceId = mine.DeviceId,
                Payload = JsonSerializer.Serialize(payload, GadgetEvents.Json), OccurredAt = now, ReceivedAt = now,
            });
            Add(GadgetEvents.Job, job.Id, JobPayload.From(job, opened));
            Add(GadgetEvents.Installment, owed.Id, InstallmentPayload.From(owed, null));
            void Step(SerialEntryType type, string number, int minute)
            {
                var step = new SerialEntryPayload(Guid.CreateVersion7(), mine.ProductId, "GPU", "RTX 4060", "A9", null, type, user, "Mara", now.AddMinutes(minute),
                    type == SerialEntryType.Sold ? Guid.CreateVersion7() : null, number, null, null, null, null, null);
                db.SerialEntries.Add(new CloudSerialEntryRecord
                {
                    Id = step.Id, TenantId = mine.TenantId, BranchId = mine.StoreId, DeviceId = mine.DeviceId, ProductId = mine.ProductId, Serial = "A9",
                    Type = type.ToString(), OccurredAt = step.OccurredAt, Payload = JsonSerializer.Serialize(step, GadgetEvents.Json),
                });
            }

            Step(SerialEntryType.Received, "DEL-1", -9);
            Step(SerialEntryType.Sold, "S-1", -5);
            Step(SerialEntryType.Sold, "S-9", -4);
            db.SaleSalespeople.Add(new CloudSaleSalespersonRecord
            {
                TenantId = mine.TenantId, UserId = user, BranchId = mine.StoreId, Name = "Mara", Quantity = 1, Amount = 1000, Cost = 600, OccurredAt = now.AddMinutes(-5),
                SaleId = await db.Sales.Where(s => s.TenantId == mine.TenantId && s.Number == "S-1").Select(s => s.Id).SingleAsync(),
            });
            await db.SaveChangesAsync();
        }

        var view = (await ViewAsync(mine, PortalReportTab.Gadgets)).Gadgets!;
        var row = view.Jobs.Single();
        (row.Number, row.Late, row.SentTo).ShouldBe(("CLM-1", true, "PC Supplier"));
        (view.Lenders.Single().Lender, view.Lenders.Single().Owed).ShouldBe(("BPI", 9000m));
        (view.ToCheck.Single().Serial, view.ToCheck.Single().Problem).ShouldBe(("A9", "Sold twice"));
        (view.Salespeople.Single().Name, view.Salespeople.Single().Amount).ShouldBe(("Mara", 1000m));
        var empty = (await ViewAsync(other, PortalReportTab.Gadgets)).Gadgets!;
        (empty.Jobs.Count, empty.Lenders.Count, empty.ToCheck.Count, empty.Salespeople.Count).ShouldBe((0, 0, 0, 0));

        await using var portal = factory.Scope(mine.TenantId);
        var dashboard = await portal.ServiceProvider.GetRequiredService<PortalDashboardHandler>()
            .GetAsync(new PortalActor(Guid.NewGuid(), mine.TenantId), null, PortalPeriodKind.Today);
        dashboard.Attention.Count(a => a.Link == "/reports?tab=gadgets").ShouldBe(2);
        var found = await portal.ServiceProvider.GetRequiredService<PortalReportsHandler>()
            .GetAsync(new PortalActor(Guid.NewGuid(), mine.TenantId), null, PortalPeriodKind.Today, PortalReportTab.Gadgets, serial: "a9");
        found.Gadgets!.Found!.Single().Steps.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Tabs_show_stock_utang_e_wallet_expenses_readings_and_food()
    {
        var mine = await SeedAsync();
        var other = await SeedAsync(size: 3);

        var stock = (await ViewAsync(mine, PortalReportTab.Stock)).Stock;
        stock.Count.ShouldBe(2);
        var rice = stock.Single(s => s.ProductId == mine.ProductId);
        rice.OnHand.ShouldBe(3m);
        rice.ReorderLevel.ShouldBe(5m);
        rice.Unit.ShouldBe("KG");

        var utang = (await ViewAsync(mine, PortalReportTab.Utang)).Balances.Single();
        utang.Balance.ShouldBe(250m);
        utang.Days31To60.ShouldBe(50m); // the payment settled 250 of the oldest charge
        utang.NotDue.ShouldBe(200m);

        var services = (await ViewAsync(mine, PortalReportTab.EWallet)).Services.Single();
        (services.Count, services.Amount, services.Fee).ShouldBe((1, 500m, 10m));
        (await ViewAsync(mine, PortalReportTab.Expenses)).Expenses.Single().Amount.ShouldBe(40m);
        (await ViewAsync(mine, PortalReportTab.Readings)).Readings.Single().Counter.ShouldBe(7);
        var food = (await ViewAsync(mine, PortalReportTab.Food)).Food;
        food.Single(f => f.Group == "Channel").Commission.ShouldBe(50m);
        food.Single(f => f.Group == "Order type").Guests.ShouldBe(3);
        (await ViewAsync(mine, PortalReportTab.Payables)).Balances.ShouldBeEmpty();

        // Another business's store id is ignored: the view stays on my business.
        var sneaky = await ViewAsync(mine, PortalReportTab.Readings, other.StoreId);
        sneaky.Store.ShouldBeNull();
        sneaky.Readings.Single().Net.ShouldBe(1000m);
    }

    [Fact]
    public async Task Monthly_file_has_every_day_with_the_tax_columns()
    {
        var mine = await SeedAsync();
        await using var scope = factory.Scope(mine.TenantId);
        var export = scope.ServiceProvider.GetRequiredService<PortalMonthlyExportHandler>();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, PortalPeriod.Zone(null)).DateTime);

        var rows = await export.DaysAsync(new PortalActor(Guid.NewGuid(), mine.TenantId), null, today.Year, today.Month);
        rows.Count.ShouldBe(DateTime.DaysInMonth(today.Year, today.Month));
        var day = rows.Single(r => r.Day == today);
        (day.SalesCount, day.Gross, day.RegularDiscounts, day.SpecialDiscounts, day.Vat, day.Total).ShouldBe((1, 1120m, 20m, 100m, 100m, 1000m));
        (day.VoidCount, day.VoidAmount, day.Returns, day.Net).ShouldBe((1, 999m, 100m, 900m));
        rows.Where(r => r.Day != today).ShouldAllBe(r => r.SalesCount == 0 && r.Total == 0);

        var csv = Encoding.UTF8.GetString(PortalMonthlyExportHandler.ToCsv(rows));
        csv.ShouldStartWith("\uFEFFDay,Store,Sales,Gross");
        csv.ShouldContain($"{today:yyyy-MM-dd},Main store,1,1120.00,20.00,100.00");
    }

    [Theory]
    [InlineData("=HYPERLINK(1)", "'=HYPERLINK(1)")]
    [InlineData("-1", "'-1")]
    [InlineData("Store, Inc.", "\"Store, Inc.\"")]
    [InlineData("Main", "Main")]
    public void Csv_cells_cannot_start_a_formula(string input, string expected) =>
        PortalMonthlyExportHandler.Cell(input).ShouldBe(expected);

    [Fact]
    public async Task Reports_and_the_monthly_file_need_a_signed_in_owner()
    {
        var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        foreach (var path in new[] { "/reports", "/reports?tab=stock", "/reports/monthly.csv?month=2026-12" })
        {
            var response = await anonymous.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.Redirect, path);
            response.Headers.Location!.ToString().ShouldContain("/login");
        }

        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await client.GetStringAsync("/login");
        (await PortalSetupTests.PostAsync(client, "/login", login, new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" }))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var codePage = await client.GetStringAsync("/login/code");
        (await PortalSetupTests.PostAsync(client, "/login/code", codePage, new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) }))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);

        foreach (var tab in Enum.GetNames<PortalReportTab>())
        {
            var page = await client.GetAsync("/reports?tab=" + tab.ToLowerInvariant());
            page.StatusCode.ShouldBe(HttpStatusCode.OK, tab);
        }

        var file = await client.GetAsync("/reports/monthly.csv?month=2026-12");
        file.StatusCode.ShouldBe(HttpStatusCode.OK);
        file.Content.Headers.ContentType!.MediaType.ShouldBe("text/csv");
        (await client.GetAsync("/reports/monthly.csv?month=nope")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Transfers_show_what_is_on_the_way_late_missing_and_received_twice()
    {
        var mine = await SeedAsync();
        await SeedAsync();
        var now = DateTimeOffset.UtcNow;
        Guid second;
        await using (var db = factory.OpenAll())
        {
            var branch = new Branch(Guid.CreateVersion7(), mine.TenantId, "B2", "Branch 2", null, now);
            second = branch.Id;
            db.Add(branch);

            void Event(Guid id, Guid transfer, string kind, string? type, object payload) => db.TransferEvents.Add(new CloudTransferEventRecord
            {
                Id = id, TransferId = transfer, TenantId = mine.TenantId, FromBranchId = mine.StoreId, ToBranchId = second, Kind = kind, EntryType = type,
                DeviceId = mine.DeviceId, Payload = System.Text.Json.JsonSerializer.Serialize(payload, TransferEntryPayload.Json), OccurredAt = now.AddDays(-5), ReceivedAt = now,
            });

            Guid Sent(string number, int daysAgo)
            {
                var id = Guid.CreateVersion7();
                Event(id, id, "transfer_sent", null, new TransferSentPayload(id, mine.TenantId, mine.StoreId, mine.DeviceId, second, "Main store", "Branch 2", number,
                    null, now.AddDays(-daysAgo), Guid.NewGuid(), "Olivia", null,
                    [new TransferLinePayload(1, mine.ProductId, "000001", "Rice", Guid.NewGuid(), "SACK", 25, "KG", 50, 40)]));
                return id;
            }

            void Entry(Guid transfer, string type, decimal qty)
            {
                var id = Guid.CreateVersion7();
                Event(id, transfer, "transfer_entry", type, new TransferEntryPayload(id, transfer, mine.TenantId, second, Guid.NewGuid(), type, false, null, null, now,
                    Guid.NewGuid(), "Ben", null, [new TransferEntryLinePayload(1, qty)]));
            }

            Sent("TRF-NEW", 0);
            Sent("TRF-LATE", 5);
            Entry(Sent("TRF-SHORT", 1), "Receipt", 45);
            var twice = Sent("TRF-TWICE", 1);
            Entry(twice, "Receipt", 50);
            Entry(twice, "Receipt", 50);
            var lost = Sent("TRF-LOST", 1);
            Entry(lost, "Receipt", 49);
            Entry(lost, "Loss", 1);
            await db.SaveChangesAsync();
        }

        var rows = (await ViewAsync(mine, PortalReportTab.Transfers)).Transfers.ToDictionary(r => r.Number);
        rows.Count.ShouldBe(5);
        rows["TRF-LATE"].Late.ShouldBeTrue();
        rows["TRF-NEW"].Late.ShouldBeFalse();
        rows["TRF-SHORT"].Missing.ShouldContain("5 KG");
        rows["TRF-TWICE"].Problem.ShouldBe(StockTransferProblem.ReceivedTwice);
        rows["TRF-LOST"].ValueLost.ShouldBe(40m);
        rows.Values.Sum(r => r.ValueOpen).ShouldBe(2000m + 2000m + 200m);
        (await ViewAsync(mine, PortalReportTab.Transfers, second)).Transfers.Count.ShouldBe(5);

        await using var scope = factory.Scope(mine.TenantId);
        var notes = (await scope.ServiceProvider.GetRequiredService<PortalDashboardHandler>()
            .GetAsync(new PortalActor(Guid.NewGuid(), mine.TenantId), null, PortalPeriodKind.Today)).Attention.Where(a => a.Kind == "transfer").Select(a => a.Text).ToList();
        notes.Count.ShouldBe(3);
        notes.ShouldContain(n => n.Contains("TRF-LATE") && n.Contains("3 days"));
        notes.ShouldContain(n => n.Contains("TRF-TWICE") && n.Contains("received twice"));
        notes.ShouldContain(n => n.Contains("TRF-SHORT") && n.Contains("missing"));
    }

    [Fact]
    public void Aging_settles_the_oldest_charges_first()
    {
        var id = Guid.NewGuid();
        var today = new DateOnly(2026, 12, 22);
        var at = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        var lines = new List<PortalLedgerLine>
        {
            new(id, 100, new DateOnly(2026, 10, 1), at),            // 82 days late
            new(id, 100, new DateOnly(2026, 12, 1), at.AddDays(30)), // 21 days late
            new(id, -150, null, at.AddDays(60)),
        };
        var b = PortalReportsHandler.Age([new PortalParty(id, "C1", "Juan", 0, 0, "Active")], lines, today).Single();
        (b.Balance, b.Over60, b.Days1To30, b.NotDue).ShouldBe((50m, 0m, 50m, 0m));
        PortalReportsHandler.Age([], [new(id, 10, null, at), new(id, -10, null, at)], today).ShouldBeEmpty();
    }
}
