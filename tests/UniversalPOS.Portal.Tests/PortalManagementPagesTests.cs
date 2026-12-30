using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Admin.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>Sprint 23 through the real pages: the owner adds a product, receives a delivery, corrects stock and looks at their stores.</summary>
[Collection(PortalCollection.Name)]
public sealed partial class PortalManagementPagesTests(PortalFactory factory)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private sealed record Business(HttpClient Client, Guid Tenant, Guid Main, Guid Branch2, Guid Device);

    /// <summary>An owner who is signed in, with two stores, one device and the usual units.</summary>
    private async Task<Business> SignedInAsync()
    {
        var email = await PortalSetupTests.CreateUserAsync(factory);
        await PortalSetupTests.FinishSetupAsync(factory, email);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await PortalSetupTests.PostAsync(client, "/login", await client.GetStringAsync("/login"), new() { ["Input.Email"] = email, ["Input.Password"] = "temporary password 1" });
        await PortalSetupTests.PostAsync(client, "/login/code", await client.GetStringAsync("/login/code"), new() { ["Input.Code"] = await PortalSetupTests.CodeAsync(factory, email) });

        Guid t;
        await using (var scope = factory.Scope())
        {
            t = await scope.ServiceProvider.GetRequiredService<PortalIdentityDbContext>().Users.Where(u => u.Email == email).Select(u => u.TenantId!.Value).SingleAsync();
        }

        await using var db = factory.OpenAll();
        var now = DateTimeOffset.UtcNow;
        var main = new Branch(Guid.CreateVersion7(), t, "MAIN", "Main store", null, now);
        var second = new Branch(Guid.CreateVersion7(), t, "TOWN", "Town branch", null, now);
        var device = new Device(Guid.CreateVersion7(), main, "Counter 1", DevicePlatform.Android, "0.34.0", now);
        db.AddRange(main, second, device);
        foreach (var (code, name, decimals) in DefaultUnits.All)
        {
            var id = SeedIds.For(t, "unit:" + code);
            db.Units.Add(new CloudUnitRecord { Id = id, TenantId = t, Code = code, Name = name, RowVersion = 1 });
            db.MasterRecords.Add(new CloudMasterRecord
            {
                TenantId = t, Kind = "unit", Id = id, RowVersion = 1, UpdatedAt = now, Origin = "device",
                Payload = JsonSerializer.Serialize(new { id, tenantId = t, code, name, decimalPlaces = decimals, isActive = true }, Web),
            });
        }

        await db.SaveChangesAsync();
        return new Business(client, t, main.Id, second.Id, device.Id);
    }

    /// <summary>Sends one form of a page that may hold several.</summary>
    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string page, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = Token().Match(page).Groups[1].Value;
        using var content = new FormUrlEncodedContent(fields);
        return await client.PostAsync(path, content);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [GeneratedRegex("name=\"id\" value=\"([^\"]+)\"")]
    private static partial Regex FormId();

    private static string Text(string html) => WebUtility.HtmlDecode(html);

    [Fact]
    public async Task Owner_adds_a_product_receives_it_and_corrects_the_count()
    {
        var b = await SignedInAsync();
        var (kg, sack) = (SeedIds.For(b.Tenant, "unit:KG"), SeedIds.For(b.Tenant, "unit:SACK"));

        // Add a product with a pack, a store price and opening stock.
        var page = await b.Client.GetStringAsync("/products/new?service=store");
        page.ShouldContain("Town branch");
        var product = Guid.Parse(FormId().Match(page).Groups[1].Value);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "newproduct", ["id"] = product.ToString(), ["sku"] = "000001", ["name"] = "Hog grower feed", ["type"] = "Stock", ["unit"] = kg.ToString(),
            ["tax"] = SeedIds.For(b.Tenant, "tax:VAT-EXEMPT").ToString(), ["newCategory"] = "Feeds", ["price"] = "not a price", [$"price.{b.Branch2}"] = "48",
            [$"open.{b.Main}"] = "100", [$"cost.{b.Main}"] = "36", ["pack.unit.0"] = sack.ToString(), ["pack.holds.0"] = "50", ["pack.price.0"] = "2,150",
            ["pack.code.0"] = "SACK-HG-1",
        };
        var refused = await PostAsync(b.Client, "/products/new?service=store", page, fields);
        var again = Text(await refused.Content.ReadAsStringAsync());
        again.ShouldContain("\"not a price\" is not a number");
        again.ShouldContain("value=\"Hog grower feed\""); // nothing typed is lost
        again.ShouldContain($"name=\"id\" value=\"{product}\"");
        fields["price"] = "46.50";
        var added = await PostAsync(b.Client, "/products/new?service=store", page, fields);
        added.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        added.Headers.Location!.ToString().ShouldEndWith($"products/{product}?added=1&service=store");
        var edit = Text(await b.Client.GetStringAsync($"/products/{product}?added=1"));
        edit.ShouldContain("Product added.");
        edit.ShouldContain("SACK-HG-1");
        Text(await b.Client.GetStringAsync("/products")).ShouldContain("Hog grower feed");
        Text(await b.Client.GetStringAsync($"/stock?store={b.Main}")).ShouldContain("Hog grower feed");
        await SaveAsync("product-new", page);
        await SaveAsync("product-edit", edit);

        // Receive two sacks at the main store.
        page = await b.Client.GetStringAsync($"/stock/receive?store={b.Main}");
        await SaveAsync("receive", page);
        var form = FormId().Match(page).Groups[1].Value;
        var received = await PostAsync(b.Client, "/stock/receive", page, new()
        {
            ["_handler"] = "receive", ["id"] = form, ["store"] = b.Main.ToString(), ["supplier"] = "Feed Depot", ["reference"] = "DR 55",
            ["item.0"] = "Hog grower feed · SACK of 50 KG · 000001", ["quantity.0"] = "2", ["cost.0"] = "1,900",
        });
        received.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var change = Text(await b.Client.GetStringAsync($"/stock/changes/{form}?saved=1"));
        change.ShouldContain("WEB-000002"); // 1 is the opening stock
        change.ShouldContain("+100");
        change.ShouldContain("₱3,800.00");
        await SaveAsync("change", change);
        Text(await b.Client.GetStringAsync("/stock/changes")).ShouldContain("Feed Depot");

        // Counted: 198 instead of 200.
        var item = $"/stock/{b.Main}/{product}";
        page = await b.Client.GetStringAsync(item);
        page.ShouldContain("200 KG");
        var corrected = await PostAsync(b.Client, item, page, new()
        {
            ["_handler"] = "correct", ["id"] = FormId().Match(page).Groups[1].Value, ["shown"] = "200.0000", ["kind"] = "Counted", ["quantity"] = "198", ["unit"] = kg.ToString(),
            ["reason"] = "Other",
        });
        var after = Text(await corrected.Content.ReadAsStringAsync());
        after.ShouldContain("Saved as WEB-000003");
        after.ShouldContain("198 KG");
        await PostAsync(b.Client, item, after, new() { ["_handler"] = "level", ["level"] = "250" });
        await SaveAsync("item", await b.Client.GetStringAsync(item));
        var low = Text(await b.Client.GetStringAsync($"/stock?store={b.Main}&low=1"));
        low.ShouldContain("Hog grower feed");
        low.ShouldContain("Low");
        await SaveAsync("stock", low);
        Text(await b.Client.GetStringAsync($"/stock?store={b.Branch2}&low=1")).ShouldContain("Nothing is low.");

        await using var db = factory.OpenAll();
        (await db.StockBalances.AsNoTracking().SingleAsync(x => x.TenantId == b.Tenant)).ShouldSatisfyAllConditions(
            x => x.BranchId.ShouldBe(b.Main), x => x.OnHand.ShouldBe(198m), x => x.AverageCost.ShouldBe(37m));
    }

    [Fact]
    public async Task My_stores_shows_each_store_with_its_devices_and_a_device_can_be_replaced()
    {
        var b = await SignedInAsync();
        var stores = Text(await b.Client.GetStringAsync("/stores"));
        stores.ShouldContain("Main store");
        stores.ShouldContain("Town branch");
        stores.ShouldContain($"devices/{b.Device}");
        await SaveAsync("stores", stores);
        var page = await b.Client.GetStringAsync($"/devices/{b.Device}");
        var made = Text(await (await PostAsync(b.Client, $"/devices/{b.Device}", page, new() { ["_handler"] = "replace" })).Content.ReadAsStringAsync());
        made.ShouldContain("Code for the new device");
        await SaveAsync("device", made);
    }

    [Fact]
    public async Task Another_business_can_not_open_or_change_any_of_it()
    {
        var mine = await SignedInAsync();
        var other = await SignedInAsync();
        Text(await other.Client.GetStringAsync("/stores")).ShouldNotContain(mine.Device.ToString());
        Text(await other.Client.GetStringAsync($"/devices/{mine.Device}")).ShouldContain("Counter not found");
        Text(await other.Client.GetStringAsync($"/stock/{mine.Main}/{Guid.CreateVersion7()}")).ShouldContain("Item not found");
        Text(await other.Client.GetStringAsync($"/stock/changes/{Guid.CreateVersion7()}")).ShouldContain("Record not found");
        var stock = await other.Client.GetAsync($"/stock?store={mine.Main}"); // falls back to their own first store
        var shown = Text(await stock.Content.ReadAsStringAsync());
        shown.ShouldContain($"stock/receive?store={other.Main}");
        shown.Replace($"stock?store={mine.Main}#content", string.Empty, StringComparison.Ordinal).ShouldNotContain(mine.Main.ToString()); // only the typed address

        await using var scope = factory.Scope(other.Tenant);
        var handler = scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Portal.PortalStockHandler>();
        await Should.ThrowAsync<UniversalPOS.Application.Portal.PortalNotFoundException>(() => handler.ReceiveAsync(new(Guid.CreateVersion7(), other.Tenant),
            new(Guid.CreateVersion7(), mine.Main, null, null, null, [new("000001", 1, 1)])));
    }

    [Fact]
    public async Task Owner_adds_and_edits_customers_and_suppliers()
    {
        var b = await SignedInAsync();
        var page = await b.Client.GetStringAsync("/customers/new");
        var id = FormId().Match(page).Groups[1].Value;
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "contact", ["id"] = id, ["name"] = "Aling Nena", ["phone"] = "0917 111 2222", ["limit"] = "1,500", ["terms"] = "15.5",
        };
        var refused = Text(await (await PostAsync(b.Client, "/customers/new", page, fields)).Content.ReadAsStringAsync());
        refused.ShouldContain("whole number from 1 to 365");
        refused.ShouldContain("value=\"Aling Nena\"");
        refused.ShouldContain($"name=\"id\" value=\"{id}\"");
        fields["terms"] = "15";
        var added = await PostAsync(b.Client, "/customers/new", page, fields);
        added.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        added.Headers.Location!.ToString().ShouldEndWith($"customers/{id}?added=1");
        await using (var db = factory.OpenAll())
        {
            db.CustomerLedger.Add(new CloudCustomerLedgerRecord { Id = Guid.CreateVersion7(), TenantId = b.Tenant, BranchId = b.Main, CustomerId = Guid.Parse(id), Type = "Charge", Amount = 350m, OccurredAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var edit = Text(await b.Client.GetStringAsync($"/customers/{id}?added=1"));
        edit.ShouldContain("CW0001");
        edit.ShouldContain("350.00");
        edit.ShouldContain("1,500");
        await SaveAsync("customer", edit);
        fields["status"] = "Blocked";
        fields["version"] = "1";
        (await PostAsync(b.Client, $"/customers/{id}", edit, fields)).Headers.Location!.ToString().ShouldEndWith($"customers/{id}?saved=1");
        Text(await (await PostAsync(b.Client, $"/customers/{id}", edit, new(fields) { ["status"] = "Active" })).Content.ReadAsStringAsync()).ShouldContain("while you were editing");
        var list = Text(await b.Client.GetStringAsync("/customers"));
        list.ShouldContain("Aling Nena");
        list.ShouldContain("Blocked");
        await SaveAsync("customers", list);
        Text(await b.Client.GetStringAsync("/suppliers")).ShouldNotContain("Aling Nena");

        page = await b.Client.GetStringAsync("/suppliers/new");
        var supplier = FormId().Match(page).Groups[1].Value;
        (await PostAsync(b.Client, "/suppliers/new", page, new() { ["_handler"] = "contact", ["id"] = supplier, ["name"] = "Juan Trading", ["person"] = "Juan", ["terms"] = "30" }))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);
        Text(await b.Client.GetStringAsync("/suppliers")).ShouldContain("Juan Trading");
        await SaveAsync("supplier", await b.Client.GetStringAsync($"/suppliers/{supplier}"));

        // Another business sees none of it.
        var other = await SignedInAsync();
        Text(await other.Client.GetStringAsync($"/customers/{id}")).ShouldContain("Customer not found");
        Text(await other.Client.GetStringAsync("/customers")).ShouldNotContain("Aling Nena");
        (await PostAsync(other.Client, $"/customers/{id}", await other.Client.GetStringAsync("/customers/new"), fields)).IsSuccessStatusCode.ShouldBeFalse();
        await using var scope = factory.Scope(other.Tenant);
        var handler = scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Portal.PortalContactsHandler>();
        await Should.ThrowAsync<UniversalPOS.Application.Portal.PortalNotFoundException>(() => handler.SaveAsync(new(Guid.CreateVersion7(), other.Tenant),
            UniversalPOS.Application.Portal.PortalContactKind.Customer, Guid.Parse(id), 2, new("Taken over", null, null, null, null, 0, null)));
        Text(await b.Client.GetStringAsync($"/customers/{id}")).ShouldNotContain("Taken over");
    }

    [Fact]
    public async Task Owner_adds_a_branch_as_far_as_the_plan_allows()
    {
        var b = await SignedInAsync();
        var page = await b.Client.GetStringAsync("/stores/new");
        var id = FormId().Match(page).Groups[1].Value;
        var fields = new Dictionary<string, string> { ["_handler"] = "branch", ["id"] = id, ["name"] = "Market branch", ["code"] = "TOWN", ["address"] = "Public market" };
        var refused = Text(await (await PostAsync(b.Client, "/stores/new", page, fields)).Content.ReadAsStringAsync());
        refused.ShouldContain("already used by Town branch");
        refused.ShouldContain("value=\"Market branch\"");
        await SaveAsync("branch-new", refused);
        fields["code"] = "B3";

        // What it sells is asked, and what was ticked stays ticked after another mistake.
        page.ShouldContain("What does this branch sell?");
        Text(await (await PostAsync(b.Client, "/stores/new", page, fields)).Content.ReadAsStringAsync()).ShouldContain("Tick what this branch sells, at least one.");
        fields["service"] = "gadgets";
        fields["code"] = "TOWN";
        (await (await PostAsync(b.Client, "/stores/new", page, fields)).Content.ReadAsStringAsync()).ShouldMatch("value=\"gadgets\"[^>]*checked");
        fields["code"] = "B3";
        var added = await PostAsync(b.Client, "/stores/new", page, fields);
        added.Headers.Location!.ToString().ShouldEndWith($"stores?added={id}");
        var list = Text(await b.Client.GetStringAsync($"/stores?added={id}"));
        list.ShouldContain("Market branch is added.");
        list.ShouldContain($"devices?store={id}#add");
        await using (var db = factory.OpenAll())
        {
            (await db.StoreModules.Where(m => m.TenantId == b.Tenant && m.BranchId == Guid.Parse(id)).ToDictionaryAsync(m => m.Module, m => m.Enabled))
                .ShouldBe(new Dictionary<string, bool> { ["store"] = false, ["food"] = false, ["fastfood"] = false, ["gadgets"] = true }, ignoreOrder: true);
        }

        await SaveAsync("branches", list);
        await SaveAsync("counters", await b.Client.GetStringAsync($"/devices?store={id}"));
        (await PostAsync(b.Client, $"/stores/{id}", await b.Client.GetStringAsync($"/stores/{id}"), new() { ["_handler"] = "branch", ["version"] = "1", ["name"] = "Market 2" }))
            .Headers.Location!.ToString().ShouldEndWith($"stores/{id}?saved=1");
        Text(await b.Client.GetStringAsync("/stores")).ShouldContain("Market 2");

        // A plan for three branches has no room for a fourth, and another business can not open this one.
        await using (var db = factory.OpenAll())
        {
            var plan = "T" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            db.Plans.Add(new CloudPlanRecord { Code = plan, Name = "Three", MaxStores = 3, Features = ["store", "central"] });
            db.Accounts.Add(new CloudAccountRecord { Id = Guid.CreateVersion7(), TenantId = b.Tenant, PlanCode = plan, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        page = await b.Client.GetStringAsync("/stores/new");
        page.ShouldNotContain("What does this branch sell?"); // one kind of selling: nothing to choose
        Text(await (await PostAsync(b.Client, "/stores/new", page, new() { ["_handler"] = "branch", ["id"] = Guid.CreateVersion7().ToString(), ["name"] = "Fourth", ["code"] = "B4" }))
            .Content.ReadAsStringAsync()).ShouldContain("Three plan is for 3 branches");
        var other = await SignedInAsync();
        Text(await other.Client.GetStringAsync($"/stores/{id}")).ShouldContain("Branch not found");
    }

    [Fact]
    public async Task Lists_are_narrowed_to_a_service_and_a_category()
    {
        var b = await SignedInAsync();
        await AddAsync("Pancit canton", "Noodles", BusinessArea.Store);
        await AddAsync("Sardines", "Canned goods", BusinessArea.Store);
        await AddAsync("Gaming laptop", "Laptops", BusinessArea.Gadgets);
        await AddAsync("Mouse", "", BusinessArea.Gadgets);
        await AddAsync("Drinking straw", "Supplies", BusinessArea.Store | BusinessArea.FastFood);

        // Computers and gadgets shows its own items and offers its own categories only.
        var page = Text(await b.Client.GetStringAsync("/products?service=gadgets"));
        await SaveAsync("products-gadgets", page);
        Listed(page).ShouldBe(["Gaming laptop", "Mouse"]);
        Options(page, "category").ShouldBe(["All categories", "Laptops", "No category"]);
        Listed(Text(await b.Client.GetStringAsync("/products?service=gadgets&category=none"))).ShouldBe(["Mouse"]);
        Listed(Text(await b.Client.GetStringAsync("/products?service=fastfood"))).ShouldBe(["Drinking straw"]);
        Listed(Text(await b.Client.GetStringAsync("/products"))).Count.ShouldBe(5);

        // Stock takes the same filter, and a category of another service or a wrong word counts as not chosen.
        var all = Text(await b.Client.GetStringAsync("/stock"));
        var noodles = Regex.Match(all, "<option value=\"([0-9a-f-]{36})\"[^>]*>Noodles<").Groups[1].Value;
        Listed(Text(await b.Client.GetStringAsync($"/stock?category={noodles}"))).ShouldBe(["Pancit canton"]);
        Listed(Text(await b.Client.GetStringAsync($"/stock?service=store&category={noodles}&q=sard"))).ShouldBeEmpty();
        Listed(Text(await b.Client.GetStringAsync($"/stock?service=gadgets&category={noodles}"))).ShouldBe(["Gaming laptop", "Mouse"]);
        Listed(Text(await b.Client.GetStringAsync("/stock?service=nonsense&category=nonsense"))).Count.ShouldBe(5);
        await SaveAsync("stock-store", await b.Client.GetStringAsync("/stock?service=store"));

        // The delivery page marks every suggestion with its category and services for the script.
        var receive = Text(await b.Client.GetStringAsync("/stock/receive"));
        await SaveAsync("receive-filter", receive);
        receive.ShouldMatch($"value=\"Pancit canton[^\"]*\" data-category=\"{noodles}\" data-services=\"store\"");
        receive.ShouldMatch("value=\"Drinking straw[^\"]*\" data-category=\"[0-9a-f-]{36}\" data-services=\"store fastfood\"");
        receive.ShouldMatch("value=\"Mouse[^\"]*\" data-category=\"none\" data-services=\"gadgets\"");

        // The version is on every page.
        page.ShouldMatch("Version [^<]*[0-9a-f]{7}<");
        PortalVersion.Text("2026-12-28 9d1fb2f").ShouldBe("Dec 28, 2026 · 9d1fb2f");

        // The menu opens the service the page is about.
        page.ShouldMatch("<details class=\"nav-service\"[^>]* open[^>]*>\\s*<summary[^>]*>.*?Computers & gadgets");
        page.ShouldMatch("href=\"products\\?service=gadgets\"[^>]*aria-current=\"page\"");
        Regex.Count(page, "aria-current=\"page\"").ShouldBe(1);

        async Task AddAsync(string name, string category, BusinessArea areas)
        {
            var path = "/products/new?service=" + PortalServices.Key(BusinessAreas.Each(areas).First());
            var form = await b.Client.GetStringAsync(path);
            var fields = new List<KeyValuePair<string, string>>
            {
                new("__RequestVerificationToken", Token().Match(form).Groups[1].Value), new("_handler", "newproduct"), new("id", FormId().Match(form).Groups[1].Value),
                new("sku", name.Replace(' ', '-')), new("name", name), new("type", "Stock"), new("unit", SeedIds.For(b.Tenant, "unit:PC").ToString()),
                new("tax", SeedIds.For(b.Tenant, "tax:VAT").ToString()), new("newCategory", category), new("price", "10"),
            };
            fields.AddRange(Enum.GetValues<BusinessArea>().Where(a => a is not BusinessArea.None and not BusinessArea.All && (areas & a) != 0)
                .Select(a => new KeyValuePair<string, string>("area", a.ToString())));
            using var content = new FormUrlEncodedContent(fields);
            (await b.Client.PostAsync(path, content)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }

        static List<string> Listed(string html) => Regex.Matches(html, "class=\"row-link\"[^>]*>([^<]+)<").Select(m => m.Groups[1].Value).ToList();

        static List<string> Options(string html, string select) =>
            Regex.Matches(Regex.Match(html, $"<select id=\"{select}\".*?</select>", RegexOptions.Singleline).Value, "<option[^>]*>([^<]+)<").Select(m => m.Groups[1].Value).ToList();
    }

    /// <summary>With PORTAL_PAGES set to a folder the pages are kept there, to look at them in a browser.</summary>
    private static Task SaveAsync(string name, string html) =>
        Environment.GetEnvironmentVariable("PORTAL_PAGES") is { Length: > 0 } folder ? File.WriteAllTextAsync(Path.Combine(folder, name + ".html"), html) : Task.CompletedTask;
}
