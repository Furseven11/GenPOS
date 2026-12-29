using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Portal;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Portal.Tests;

/// <summary>Unpaid deliveries and payments to suppliers through the real pages (docs/SPRINT-29.md).</summary>
public sealed partial class PortalManagementPagesTests
{
    [GeneratedRegex("name=\"payment\" value=\"([0-9a-f-]{36})\"")]
    private static partial Regex PaymentId();

    private async Task<(Business B, Guid Supplier, Guid Product)> OwingAsync()
    {
        var b = await SignedInAsync();
        var supplier = Guid.CreateVersion7();
        await using var scope = factory.Scope(b.Tenant);
        await scope.ServiceProvider.GetRequiredService<PortalContactsHandler>().AddAsync(new PortalActor(Guid.CreateVersion7(), b.Tenant), PortalContactKind.Supplier,
            supplier, null, new("Feed Depot", null, null, null, null, 0, 30));
        return (b, supplier, await AddProductAsync(b, "000001", "Hog feeds"));
    }

    private static async Task<HttpResponseMessage> ReceiveAsync(Business b, string paid, string? amount = null, string? due = null, string supplier = "feed depot",
        string quantity = "10", string cost = "100.555")
    {
        var page = await b.Client.GetStringAsync($"/stock/receive?store={b.Main}");
        return await PostAsync(b.Client, "/stock/receive", page, new()
        {
            ["_handler"] = "receive", ["id"] = Guid.Parse(FormId().Match(page).Groups[1].Value).ToString(), ["store"] = b.Main.ToString(), ["supplier"] = supplier,
            ["item.0"] = "000001", ["quantity.0"] = quantity, ["cost.0"] = cost, ["paid"] = paid, ["paidamount"] = amount ?? string.Empty, ["due"] = due ?? string.Empty,
        });
    }

    private async Task<List<CloudSupplierLedgerRecord>> LedgerAsync(Business b)
    {
        await using var db = factory.OpenAll();
        return await db.SupplierLedger.Where(l => l.TenantId == b.Tenant).OrderBy(l => l.OccurredAt).ThenByDescending(l => l.Amount).ToListAsync();
    }

    [Fact]
    public async Task An_unpaid_delivery_is_owed_paid_and_shown()
    {
        var (b, supplier, _) = await OwingAsync();
        await SaveAsync("receive-unpaid", await b.Client.GetStringAsync($"/stock/receive?store={b.Main}"));
        var saved = await ReceiveAsync(b, "none");
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var line = (await LedgerAsync(b)).ShouldHaveSingleItem();
        line.Amount.ShouldBe(1005.55m);
        line.BranchId.ShouldBe(b.Main);
        line.SupplierId.ShouldBe(supplier);
        line.Type.ShouldBe("Delivery");
        line.ReferenceNumber.ShouldBe("WEB-000001");
        var manila = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        line.DueDate!.Value.ShouldBeInRange(manila.AddDays(29), manila.AddDays(30)); // the supplier's 30 days
        var change = Text(await b.Client.GetStringAsync(saved.Headers.Location));
        change.ShouldContain("₱1,005.55");
        change.ShouldContain("What you owe for it is taken back too.");
        await SaveAsync("change-unpaid", change);

        // Partly paid, with a due date of its own.
        (await ReceiveAsync(b, "part", "400", manila.AddDays(7).ToString("yyyy-MM-dd"), quantity: "5", cost: "200")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var lines = await LedgerAsync(b);
        lines.Skip(1).Select(l => l.Amount).ShouldBe([1000m, -400m]);
        lines[1].DueDate.ShouldBe(manila.AddDays(7));

        // Paid in full writes nothing in the account.
        (await ReceiveAsync(b, "full")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await LedgerAsync(b)).Count.ShouldBe(3);

        // A payment on the supplier's page, sent twice by mistake.
        var page = await b.Client.GetStringAsync($"/suppliers/{supplier}");
        Text(page).ShouldContain("₱1,605.55");
        await SaveAsync("supplier-owed", page);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "pay", ["payment"] = PaymentId().Match(page).Groups[1].Value, ["paystore"] = b.Main.ToString(), ["amount"] = "605.55", ["paynote"] = "GCash 123",
        };
        var paid = await PostAsync(b.Client, $"/suppliers/{supplier}", page, fields);
        paid.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await PostAsync(b.Client, $"/suppliers/{supplier}", page, fields)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        page = Text(await b.Client.GetStringAsync(paid.Headers.Location));
        page.ShouldContain("Payment WEB-P00001 is saved.");
        page.ShouldContain("GCash 123");
        page.ShouldContain("₱1,000.00</strong>");
        page.ShouldContain("value=\"Feed Depot\""); // the details form is untouched by the other form
        await SaveAsync("supplier-paid", page);
        Text(await b.Client.GetStringAsync("/reports?tab=payables")).ShouldContain("₱1,000.00");

        // Not a number: nothing saved, and the supplier's details stay in their boxes.
        var wrong = Text(await (await PostAsync(b.Client, $"/suppliers/{supplier}", page, new(fields) { ["payment"] = Guid.CreateVersion7().ToString(), ["amount"] = "0" }))
            .Content.ReadAsStringAsync());
        wrong.ShouldContain("above zero");
        wrong.ShouldContain("value=\"Feed Depot\"");

        // Taken back once.
        var payment = (await LedgerAsync(b)).Single(l => l.ReferenceNumber == "WEB-P00001");
        var back = new Dictionary<string, string> { ["_handler"] = "takeback", ["line"] = payment.Id.ToString() };
        (await PostAsync(b.Client, $"/suppliers/{supplier}", page, back)).Headers.Location!.ToString().ShouldContain("paid=back");
        Text(await (await PostAsync(b.Client, $"/suppliers/{supplier}", page, back)).Content.ReadAsStringAsync()).ShouldContain("already taken back");
        (await LedgerAsync(b)).Sum(l => l.Amount).ShouldBe(1605.55m);
    }

    [Fact]
    public async Task Cancelling_a_delivery_takes_the_debt_back_and_keeps_what_was_paid()
    {
        var (b, supplier, _) = await OwingAsync();
        var saved = await ReceiveAsync(b, "part", "300", quantity: "10", cost: "100");
        var path = "/" + saved.Headers.Location!.ToString().Split('?')[0].TrimStart('/');
        path = path[path.IndexOf("/stock/", StringComparison.Ordinal)..];
        var page = await b.Client.GetStringAsync(path);
        Text(page).ShouldContain("stays as an advance");
        Text(await (await PostAsync(b.Client, path, page, new() { ["_handler"] = "cancel", ["sure"] = "yes" })).Content.ReadAsStringAsync()).ShouldContain("Cancelled with WEB-000002");
        var lines = await LedgerAsync(b);
        lines.Select(l => (l.Type, l.Amount)).ShouldBe([("Delivery", 1000m), ("Payment", -300m), ("DeliveryReversal", -1000m)], ignoreOrder: true);
        Text(await b.Client.GetStringAsync($"/suppliers/{supplier}")).ShouldContain("₱300.00 advance");
    }

    [Fact]
    public async Task A_debt_needs_a_known_supplier_a_cost_and_a_real_part()
    {
        var (b, supplier, product) = await OwingAsync();
        (string Paid, string? Amount, string Supplier, string Cost, string Says)[] cases =
        [
            ("none", null, "", "100", "Choose the supplier"), ("none", null, "Somebody new", "100", "is not one of your suppliers yet"),
            ("none", null, "Feed Depot", "0", "Type the costs"), ("part", null, "Feed Depot", "100", "how much you paid"),
            ("part", "1000", "Feed Depot", "100", "is not a part of it"),
        ];
        foreach (var c in cases)
        {
            Text(await (await ReceiveAsync(b, c.Paid, c.Amount, supplier: c.Supplier, cost: c.Cost)).Content.ReadAsStringAsync()).ShouldContain(c.Says);
        }

        (await LedgerAsync(b)).ShouldBeEmpty();
        await using (var db = factory.OpenAll())
        {
            (await db.StockMovements.CountAsync(m => m.TenantId == b.Tenant && m.ProductId == product)).ShouldBe(0);
        }

        // Another business can't pay into this account or take a payment back.
        var other = await SignedInAsync();
        await using var theirs = factory.Scope(other.Tenant);
        var handler = theirs.ServiceProvider.GetRequiredService<PortalPayablesHandler>();
        var actor = new PortalActor(Guid.CreateVersion7(), other.Tenant);
        await Should.ThrowAsync<PortalNotFoundException>(() => handler.PayAsync(actor, new(Guid.CreateVersion7(), other.Main, supplier, 5, null)));
        await Should.ThrowAsync<PortalNotFoundException>(() => handler.PayAsync(actor, new(Guid.CreateVersion7(), b.Main, supplier, 5, null)));
        (await handler.ViewAsync(actor, supplier)).Lines.ShouldBeEmpty();

        // A payment of a counter is voided there.
        var till = Guid.CreateVersion7();
        await using (var db = factory.OpenAll())
        {
            db.SupplierLedger.Add(new CloudSupplierLedgerRecord { Id = till, TenantId = b.Tenant, BranchId = b.Main, SupplierId = supplier, Type = "Payment", Amount = -50m, OccurredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await using var mine = factory.Scope(b.Tenant);
        (await Should.ThrowAsync<PortalCatalogException>(() => mine.ServiceProvider.GetRequiredService<PortalPayablesHandler>()
            .TakeBackAsync(new(Guid.CreateVersion7(), b.Tenant), supplier, till))).Message.ShouldContain("made on a counter");
    }
}
