using System.Net;
using System.Text.RegularExpressions;
using static UniversalPOS.Provider.Tests.ProviderFactory;

namespace UniversalPOS.Provider.Tests;

[Collection(ProviderCollection.Name)]
public sealed partial class ProviderClientTests(ProviderFactory factory)
{
    [Fact]
    public async Task A_new_client_gets_the_next_number_and_a_link_that_is_shown_once()
    {
        var (client, _) = await factory.SignedInAsync();
        var email = $"o{Guid.NewGuid():N}@example.com";
        Dictionary<string, string> form() => new()
        {
            ["business"] = "Aling <Nena>", ["owner"] = "Nena", ["email"] = email, ["phone"] = "0917", ["note"] = "private note", ["plan"] = "TRIAL",
            ["module"] = "food", ["ends"] = "", ["stores"] = "", ["devices"] = "",
        };
        var added = await (await PostAsync(client, "/clients/new", form())).Content.ReadAsStringAsync();
        var number = int.Parse(ClientNumber().Match(added).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        added.ShouldContain("https://pos.fourseventechnology.com/welcome?code=");
        var code = Code().Match(added).Groups[1].Value;
        (await (await PostAsync(client, "/clients/new", form())).Content.ReadAsStringAsync()).ShouldContain("already belongs to a client");

        var trials = await client.GetStringAsync("/clients?show=trial&q=" + email);
        trials.ShouldContain(number.ToString("D4", System.Globalization.CultureInfo.InvariantCulture));
        trials.ShouldContain("Aling &lt;Nena&gt;");
        trials.ShouldContain("30 days from first device");
        trials.ShouldContain("Waiting for the owner");
        (await client.GetStringAsync("/clients?show=suspended&q=" + email)).ShouldNotContain("Aling");
        (await factory.RowsAsync($"SELECT count(*) FROM portal.owner_invites WHERE code_hash LIKE '%{code}%'")).ShouldBe(["0"]); // only its hash is kept
        var log = await client.GetStringAsync("/activity");
        log.ShouldContain("Client added");
        log.ShouldNotContain("private note");
    }

    [Fact]
    public async Task Trial_is_extended_and_moved_to_a_paid_plan_with_its_records_untouched()
    {
        var (client, _) = await factory.SignedInAsync();
        var (account, tenant, business) = await factory.ClientAsync();
        var path = $"/clients/{account}";
        (await client.GetStringAsync(path)).ShouldContain("Trial");
        var before = DateTimeOffset.Parse((await factory.RowsAsync($"SELECT to_char(ends_at at time zone 'utc', 'YYYY-MM-DD\"T\"HH24:MI:SS\"Z\"') FROM platform.accounts WHERE id = '{account}'"))[0], System.Globalization.CultureInfo.InvariantCulture);
        (await (await PostAsync(client, path, new() { ["days"] = "10" }, "extend")).Content.ReadAsStringAsync()).ShouldContain("Extended");
        (await factory.RowsAsync($"SELECT round(extract(epoch FROM ends_at - timestamptz '{before:yyyy-MM-dd HH:mm:ss}+00') / 86400) FROM platform.accounts WHERE id = '{account}'")).ShouldBe(["10"]);

        PathOf(await PostAsync(client, path + "/service", new() { ["plan"] = "PAID", ["ends"] = "2027-12-31", ["stores"] = "2", ["devices"] = "5" })).ShouldBe(path);
        (await factory.RowsAsync($"SELECT plan_code || ' ' || (ends_at at time zone 'Asia/Manila')::text || ' ' || max_stores || ' ' || max_devices FROM platform.accounts WHERE id = '{account}'"))
            .ShouldBe(["PAID 2027-12-31 23:59:59 2 5"]);
        // Saving the same date again must not move the end.
        PathOf(await PostAsync(client, path + "/service", new() { ["plan"] = "PAID", ["ends"] = "2027-12-31", ["stores"] = "" })).ShouldBe(path);
        (await factory.RowsAsync($"SELECT count(*) FROM reporting.sales WHERE tenant_id = '{tenant}'")).ShouldBe(["1"]);
        (await client.GetStringAsync("/clients?show=trial")).ShouldNotContain(business);
    }

    [Fact]
    public async Task Pressing_extend_twice_adds_the_days_once()
    {
        var (client, _) = await factory.SignedInAsync();
        var (account, tenant, _) = await factory.ClientAsync();
        var page = await client.GetStringAsync($"/clients/{account}");
        var fields = Regex.Matches(page, "<input type=\"hidden\" name=\"(?<n>__RequestVerificationToken|ends)\" value=\"(?<v>[^\"]*)\"")
            .DistinctBy(m => m.Groups["n"].Value).ToDictionary(m => m.Groups["n"].Value, m => WebUtility.HtmlDecode(m.Groups["v"].Value));
        fields.Keys.ShouldContain("ends");
        (fields["days"], fields["_handler"]) = ("30", "extend");

        (await SendAsync()).ShouldContain("Extended.");
        (await SendAsync()).ShouldContain("Not extended");
        (await factory.RowsAsync($"SELECT count(*) FROM portal.audit_log WHERE action = 'provider.extended' AND tenant_id = '{tenant}'")).ShouldBe(["1"]);

        async Task<string> SendAsync()
        {
            using var form = new FormUrlEncodedContent(fields);
            return await (await client.PostAsync(new Uri($"/clients/{account}", UriKind.Relative), form)).Content.ReadAsStringAsync();
        }
    }

    [Fact]
    public async Task Suspending_and_blocking_need_the_code_again()
    {
        var (client, email) = await factory.SignedInAsync();
        var (account, tenant, _) = await factory.ClientAsync();
        async Task<string> StatusAsync() => (await factory.RowsAsync($"SELECT status FROM platform.accounts WHERE id = '{account}'"))[0];
        var path = $"/clients/{account}/suspend";
        (await (await PostAsync(client, path, new() { ["reason"] = "x", ["code"] = "000000" })).Content.ReadAsStringAsync()).ShouldContain("not right");
        (await StatusAsync()).ShouldBe("Active");
        PathOf(await PostAsync(client, path, new() { ["reason"] = "not paid", ["code"] = await factory.CodeAsync(email) })).ShouldBe($"/clients/{account}");
        (await StatusAsync()).ShouldBe("Suspended");
        (await (await PostAsync(client, path, new() { ["reason"] = "", ["code"] = await factory.CodeAsync(email) })).Content.ReadAsStringAsync()).ShouldContain("just used");
        factory.Forget(email);
        PathOf(await PostAsync(client, path, new() { ["reason"] = "", ["code"] = await factory.CodeAsync(email) })).ShouldBe($"/clients/{account}");
        (await StatusAsync()).ShouldBe("Active");

        factory.Forget(email);
        PathOf(await PostAsync(client, $"/devices/{tenant}/block", new() { ["reason"] = "stolen", ["code"] = await factory.CodeAsync(email) })).ShouldBe($"/clients/{account}");
        (await factory.RowsAsync($"SELECT status FROM identity.device_credentials WHERE device_id = '{tenant}'")).ShouldBe(["Revoked"]);
        (await client.GetStringAsync($"/clients/{account}")).ShouldContain("Blocked");
    }

    [Fact]
    public async Task Owner_reset_goes_to_the_owner_by_email_and_the_provider_never_sees_the_link()
    {
        var (client, email) = await factory.SignedInAsync();
        var (account, tenant, _) = await factory.ClientAsync();
        await factory.RowsAsync($"""
            INSERT INTO portal."AspNetUsers" (id, tenant_id, user_name, normalized_user_name, email, normalized_email, email_confirmed, phone_number_confirmed, two_factor_enabled,
                lockout_enabled, access_failed_count, must_finish_setup, must_choose_password, display_name, created_at, account_id)
                VALUES ('{tenant}', '{tenant}', '{tenant}', '{tenant}', '{tenant:N}@example.com', '{tenant:N}@EXAMPLE.COM', true, false, true, true, 0, false, false, 'Owner', now(), '{account}');
            INSERT INTO portal."AspNetUserLogins" (login_provider, provider_key, provider_display_name, user_id) VALUES ('Google', '{tenant}', 'Google', '{tenant}');
            """);
        var page = await client.GetStringAsync($"/clients/{account}");
        page.ShouldContain("Google linked");
        page.ShouldNotContain("Make a sign-in link");
        PathOf(await PostAsync(client, $"/clients/{account}/owners/{tenant}/reset", new() { ["code"] = await factory.CodeAsync(email) })).ShouldBe($"/clients/{account}");
        (await factory.RowsAsync($"SELECT by_email::text || (code_hash IS NULL)::text FROM portal.owner_invites WHERE user_id = '{tenant}'")).ShouldBe(["truetrue"]);
        var after = await client.GetStringAsync($"/clients/{account}");
        after.ShouldContain("waits to be emailed");
        after.ShouldNotContain("welcome?code=");
    }

    [Fact]
    public async Task Modules_are_switched_and_one_way_of_selling_must_stay()
    {
        var (client, _) = await factory.SignedInAsync();
        var (account, _, _) = await factory.ClientAsync();
        var path = $"/clients/{account}";
        (await (await PostAsync(client, path, new() { ["module"] = "fastfood" }, "modules")).Content.ReadAsStringAsync()).ShouldContain("Modules saved");
        (await factory.RowsAsync($"SELECT module || included::text FROM platform.account_modules WHERE account_id = '{account}' ORDER BY 1")).ShouldContain("fastfoodtrue");
        (await (await PostAsync(client, path, new() { ["module"] = "recipes" }, "modules")).Content.ReadAsStringAsync()).ShouldContain("at least one way of selling");
        (await (await PostAsync(client, path, new() { ["module"] = "nonsense" }, "modules")).Content.ReadAsStringAsync()).ShouldContain("Unknown module");
    }

    [Fact]
    public async Task Records_open_only_after_the_owner_allows_and_close_when_time_is_up()
    {
        var (client, _) = await factory.SignedInAsync();
        var (account, tenant, business) = await factory.ClientAsync();
        var path = $"/clients/{account}/records";
        foreach (var tab in new[] { "", "?tab=sales", "?tab=stock", "?tab=readings" })
        {
            (await client.GetStringAsync(path + tab)).ShouldContain("records are closed");
        }

        (await (await PostAsync(client, path, new() { ["reason"] = " " }, "ask")).Content.ReadAsStringAsync()).ShouldContain("Say why");
        var asked = await (await PostAsync(client, path, new() { ["reason"] = "Total looks wrong" }, "ask")).Content.ReadAsStringAsync();
        asked.ShouldContain("Nothing opens until they allow it");
        (await client.GetStringAsync(path + "?tab=sales")).ShouldNotContain("1,234.50");

        var visit = (await factory.RowsAsync($"SELECT id FROM platform.support_visits WHERE tenant_id = '{tenant}'"))[0];
        (await factory.RowsAsync($"SELECT platform.answer_visit('{visit}', gen_random_uuid(), true)", "tm_portal", tenant)).ShouldBe(["True"]);
        var sales = await client.GetStringAsync(path + "?tab=sales");
        sales.ShouldContain("1,234.50");
        sales.ShouldContain("Total looks wrong");
        (await client.GetStringAsync(path)).ShouldContain("1,234.50");
        foreach (var tab in new[] { "?tab=stock", "?tab=readings&period=month" })
        {
            (await client.GetStringAsync(path + tab)).ShouldContain("You are viewing");
        }

        // Another client stays closed, and the owner has a line for each page.
        var (other, _, _) = await factory.ClientAsync();
        (await client.GetStringAsync($"/clients/{other}/records?tab=sales")).ShouldContain("records are closed");
        (await factory.RowsAsync($"SELECT count(*) FROM portal.audit_log WHERE tenant_id = '{tenant}' AND action = 'provider.records_viewed'")).ShouldBe(["4"]);

        await factory.RowsAsync($"UPDATE platform.support_visits SET open_until = now() - interval '1 second' WHERE id = '{visit}' RETURNING ''");
        var late = await client.GetStringAsync(path + "?tab=sales");
        late.ShouldContain("records are closed");
        late.ShouldNotContain("1,234.50");
        late.ShouldContain(business);
        (await client.GetStringAsync($"/clients/{account}")).ShouldNotContain("1,234.50");
    }

    [Fact]
    public async Task The_list_shows_when_each_client_joined_and_last_signed_in_and_finds_them_by_mobile_number()
    {
        var (client, _) = await factory.SignedInAsync();
        var (account, tenant, business) = await factory.ClientAsync();
        (await client.GetStringAsync("/clients?q=" + business)).ShouldContain("Never");
        await factory.RowsAsync($"""
            INSERT INTO portal."AspNetUsers" (id, tenant_id, user_name, normalized_user_name, email, normalized_email, email_confirmed, phone_number_confirmed, two_factor_enabled,
                lockout_enabled, access_failed_count, must_finish_setup, must_choose_password, display_name, created_at, account_id)
                VALUES ('{tenant}', '{tenant}', '{tenant}', '{tenant}', '{tenant:N}@example.com', '{tenant:N}@EXAMPLE.COM', true, false, true, true, 0, false, false, 'Owner', now(), '{account}');
            SET session_replication_role = replica;
            INSERT INTO portal.audit_log (tenant_id, user_id, action, at, prev_hash, hash) VALUES ('{tenant}', '{tenant}', 'portal.signed_in', now() - interval '3 days', '', '{tenant}');
            """);
        await PostAsync(client, $"/clients/{account}", new() { ["business"] = "", ["owner"] = "Nena", ["phone"] = "0918" + tenant.ToString("N")[^6..], ["note"] = "" }, "notes");
        foreach (var sort in new[] { "number", "name", "joined", "seen", "plan", "nonsense" })
        {
            var page = await client.GetStringAsync($"/clients?sort={sort}&q=0918{tenant.ToString("N")[^6..]}");
            page.ShouldContain(business);
            page.ShouldContain("3 days ago");
        }
    }

    [Fact]
    public async Task Problems_name_the_client_but_never_what_was_in_the_record()
    {
        var (client, _) = await factory.SignedInAsync();
        var (account, tenant, business) = await factory.ClientAsync();
        await factory.RowsAsync($"""
            SET session_replication_role = replica;
            INSERT INTO sync.sync_inbox (id, event_id, tenant_id, branch_id, source_device_id, event_type, aggregate_type, aggregate_id, schema_version, payload, occurred_at, received_at, processing_status, error)
                VALUES (gen_random_uuid(), gen_random_uuid(), '{tenant}', '{tenant}', '{tenant}', 'sales.sale.completed', 'sale', gen_random_uuid(), 1, '[]', now(), now(), 'parked',
                    'Unreadable record: The input string ''Juan dela Cruz'' was not in a correct format.');
            SELECT platform.log_error('portal', '{tenant}', '/reports/sales', 'TimeoutException')::text;
            SELECT platform.log_error('portal', '{tenant}', '/reports/sales', 'TimeoutException')::text;
            SELECT platform.log_error('app', '{tenant}', 'SaveSaleHandler.HandleAsync, app 0.29.0', 'NullReferenceException')::text;
            """);
        foreach (var path in new[] { "/problems", $"/clients/{account}" })
        {
            var page = await client.GetStringAsync(path);
            page.ShouldContain("1 upload was set aside");
            page.ShouldContain("The server could not read what was sent");
            page.ShouldContain("A page of the owner portal failed 2 times");
            page.ShouldContain("The app on a device had an error");
            page.ShouldContain("SaveSaleHandler.HandleAsync, app 0.29.0, NullReferenceException");
            page.ShouldNotContain("Juan");
        }

        (await client.GetStringAsync("/problems")).ShouldContain(business);
        (await client.GetStringAsync("/problems?show=app")).ShouldContain(business);
        (await client.GetStringAsync("/problems?show=owners")).ShouldNotContain(business);
        var (other, _, _) = await factory.ClientAsync();
        (await client.GetStringAsync($"/clients/{other}")).ShouldNotContain("set aside</strong>");
    }

    [Fact]
    public async Task The_off_switch_needs_the_code_and_never_stops_a_way_of_selling()
    {
        var (client, email) = await factory.SignedInAsync();
        async Task<List<string>> OffAsync() => await factory.RowsAsync("SELECT module FROM platform.stopped_features ORDER BY 1");
        const string path = "/features/eservices";
        (await (await PostAsync(client, path, new() { ["reason"] = "x", ["code"] = "000000" })).Content.ReadAsStringAsync()).ShouldContain("not right");
        (await OffAsync()).ShouldBeEmpty();
        PathOf(await PostAsync(client, path, new() { ["reason"] = "wrong fees", ["code"] = await factory.CodeAsync(email) })).ShouldBe("/features");
        (await OffAsync()).ShouldBe(["eservices"]);
        (await client.GetStringAsync("/")).ShouldContain("off for every client");
        var log = await client.GetStringAsync("/activity");
        log.ShouldContain("Feature switched off for everyone");
        log.ShouldContain("wrong fees");
        factory.Forget(email);
        PathOf(await PostAsync(client, path, new() { ["reason"] = "", ["code"] = await factory.CodeAsync(email) })).ShouldBe("/features");
        (await OffAsync()).ShouldBeEmpty();
        foreach (var no in new[] { "store", "food", "fastfood", "gadgets", "nonsense" })
        {
            (await client.GetStringAsync("/features/" + no)).ShouldContain("Feature not found");
        }
    }

    [Fact]
    public async Task Every_page_opens_with_nothing_blocked_by_the_page_rules()
    {
        var (client, _) = await factory.SignedInAsync();
        var (account, tenant, _) = await factory.ClientAsync();
        foreach (var path in new[] { "/", "/clients", "/clients/new", $"/clients/{account}", $"/clients/{account}/service", $"/clients/{account}/suspend", $"/devices/{tenant}/block", "/devices", "/plans", "/activity", "/problems", "/problems?show=errors", "/features", "/features/eservices", "/clients?sort=seen" })
        {
            var response = await client.GetAsync(path);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            response.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("default-src 'self'");
            var html = await response.Content.ReadAsStringAsync();
            html.ShouldNotContain(" style=", Case.Sensitive, path);
            html.ShouldNotContain("1,234.50", Case.Sensitive, path);
        }

        (await client.GetAsync("/provider.css")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/app.css")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [GeneratedRegex(@"Client (\d{4}) is added")]
    private static partial Regex ClientNumber();

    [GeneratedRegex(@"welcome\?code=([\w-]+)")]
    private static partial Regex Code();
}
