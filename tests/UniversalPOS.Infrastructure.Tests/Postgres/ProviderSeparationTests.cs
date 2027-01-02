using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using UniversalPOS.Application;
using UniversalPOS.Application.Abstractions.Provider;
using UniversalPOS.Application.Provider;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Infrastructure.Postgres;

namespace UniversalPOS.Infrastructure.Tests.Postgres;

/// <summary>
/// Sprint 16: the provider manages clients without being able to read their records, and a support visit opens one client's
/// reports only while that client's owner allows it. Checked against PostgreSQL itself, with the real logins.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ProviderSeparationTests(PostgresFixture fixture)
{
    private static readonly ProviderActor Me = new(Guid.CreateVersion7(), "Provider");

    [Fact]
    public async Task The_provider_login_has_rights_on_its_own_tables_only()
    {
        // A new right shows up here: adding one is a decision about the clients' privacy.
        (await RowsAsync("postgres", null, """
            SELECT format('%s.%s', n.nspname, c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'v', 'm', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_toast%'
              AND has_any_column_privilege('tm_provider', c.oid, 'SELECT, INSERT, UPDATE, REFERENCES') ORDER BY 1
            """)).ShouldBe(["provider.AspNetUserClaims", "provider.AspNetUserLogins", "provider.AspNetUserTokens", "provider.AspNetUsers", "provider.clients"], ignoreOrder: true);
        (await RowsAsync("postgres", null, """
            SELECT format('%s.%s', n.nspname, p.proname) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE p.prosecdef AND n.nspname <> 'provider' AND has_function_privilege('tm_provider', p.oid, 'EXECUTE')
              AND has_schema_privilege('tm_provider', n.oid, 'USAGE') ORDER BY 1
            """)).ShouldBe(["portal.lock_audit"]);
        (await RowsAsync("postgres", null, "SELECT rolbypassrls::text || rolsuper::text FROM pg_roles WHERE rolname IN ('tm_provider', 'tm_visit')")).ShouldBe(["falsefalse", "falsefalse"]);
    }

    [Theory]
    [InlineData("tm_api")]
    [InlineData("tm_portal")]
    [InlineData("tm_visit")]
    public async Task Other_logins_can_not_use_the_provider_functions(string role)
    {
        await RefusedAsync(role, null, "SELECT count(*)::text FROM provider.client_list()");
        await RefusedAsync(role, null, "SELECT count(*)::text FROM provider.clients");
    }

    [Fact]
    public async Task The_provider_login_can_not_read_records_add_people_allow_a_visit_or_forge_a_line()
    {
        var client = await ClientAsync();
        foreach (var sql in new[]
        {
            "SELECT count(*)::text FROM reporting.sales", "SELECT count(*)::text FROM sync.master_records", "SELECT count(*)::text FROM portal.\"AspNetUsers\"",
            "SELECT count(*)::text FROM platform.accounts", "SELECT count(*)::text FROM portal.owner_invites", "SELECT count(*)::text FROM portal.audit_log",
            "UPDATE platform.support_visits SET allowed = true", $"SELECT platform.answer_visit('{client.Visit}', '{Me.UserId}', true)::text",
            "DELETE FROM provider.clients", "SET ROLE tm_visit", "SET ROLE tm_migrate",
            "INSERT INTO provider.\"AspNetUsers\" (id, display_name) VALUES (gen_random_uuid(), 'x')",
            "SELECT portal.append_audit(null, null, 'portal.signed_in', '', now(), '', '')::text",
        })
        {
            await RefusedAsync("tm_provider", client.Tenant, sql);
        }

        (await Should.ThrowAsync<PostgresException>(() => RowsAsync("tm_provider", null,
            "SELECT provider.append_audit(null, null, 'portal.signed_in', '', now(), '', '')::text"))).MessageText.ShouldBe("Not a provider action.");
    }

    [Fact]
    public async Task A_visit_shows_nothing_until_the_owner_allows_it_and_nothing_after_it_ends()
    {
        var (a, b) = (await ClientAsync(), await ClientAsync());
        var tables = await RowsAsync("postgres", null, """
            SELECT format('%I.%I', n.nspname, c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'r' AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND has_any_column_privilege('tm_visit', c.oid, 'SELECT') ORDER BY 1
            """);
        tables.ShouldBe(
        [
            "identity.devices", "organization.branches", "reporting.expenses", "reporting.products", "reporting.sale_payments", "reporting.sale_returns",
            "reporting.sales", "reporting.stock_expiries", "reporting.stock_levels", "reporting.stock_movements", "reporting.units", "reporting.z_readings",
        ]);
        async Task SeesAsync(string rows)
        {
            foreach (var table in tables.Where(t => t is "reporting.sales" or "organization.branches" or "identity.devices"))
            {
                (await RowsAsync("tm_visit", a.Tenant, $"SELECT count(tenant_id)::text FROM {table}")).ShouldBe([rows], table);
            }

            (await RowsAsync("tm_visit", b.Tenant, "SELECT count(tenant_id)::text FROM reporting.sales")).ShouldBe(["0"], "another client");
            (await RowsAsync("tm_visit", null, "SELECT count(tenant_id)::text FROM reporting.sales")).ShouldBe(["0"], "no client");
        }

        await SeesAsync("0"); // asked, not answered
        (await RowsAsync("tm_portal", b.Tenant, $"SELECT platform.answer_visit('{a.Visit}', gen_random_uuid(), true)::text")).ShouldBe(["false"], "another owner");
        await SeesAsync("0");
        (await RowsAsync("tm_portal", a.Tenant, $"SELECT platform.answer_visit('{a.Visit}', gen_random_uuid(), true)::text")).ShouldBe(["true"]);
        await SeesAsync("1");
        (await RowsAsync("postgres", null, $"SELECT (open_until - answered_at)::text FROM platform.support_visits WHERE id = '{a.Visit}'")).ShouldBe(["01:00:00"]);

        // The hour is over.
        await RowsAsync("postgres", null, $"UPDATE platform.support_visits SET open_until = now() - interval '1 second' WHERE id = '{a.Visit}' RETURNING ''");
        await SeesAsync("0");
        await RowsAsync("postgres", null, $"UPDATE platform.support_visits SET open_until = now() + interval '1 minute' WHERE id = '{a.Visit}' RETURNING ''");
        await SeesAsync("1");

        // The owner stops it early, and it can't be opened again.
        (await RowsAsync("tm_portal", a.Tenant, $"SELECT platform.end_visit('{a.Visit}')::text")).ShouldBe(["true"]);
        await SeesAsync("0");
        (await RowsAsync("tm_portal", a.Tenant, $"SELECT platform.answer_visit('{a.Visit}', gen_random_uuid(), true)::text")).ShouldBe(["false"]);
    }

    [Fact]
    public async Task A_refused_or_old_request_opens_nothing_and_the_next_one_can_be_asked()
    {
        var a = await ClientAsync();
        await using var services = Provider();
        await using var scope = services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ProviderClientsHandler>();
        (await Should.ThrowAsync<ProviderException>(() => handler.RequestVisitAsync(Me, a.Account, "second request"))).Message.ShouldContain("already");

        (await RowsAsync("tm_portal", a.Tenant, $"SELECT platform.answer_visit('{a.Visit}', gen_random_uuid(), false)::text")).ShouldBe(["true"]);
        (await RowsAsync("tm_visit", a.Tenant, "SELECT count(tenant_id)::text FROM reporting.sales")).ShouldBe(["0"]);
        (await RowsAsync("tm_portal", a.Tenant, $"SELECT platform.answer_visit('{a.Visit}', gen_random_uuid(), true)::text")).ShouldBe(["false"]);

        (await Should.ThrowAsync<ProviderException>(() => handler.RequestVisitAsync(Me, a.Account, "  "))).Message.ShouldContain("why");
        await handler.RequestVisitAsync(Me, a.Account, "asked again");
        await RowsAsync("postgres", null, $"UPDATE platform.support_visits SET request_ends_at = now() - interval '1 second' WHERE tenant_id = '{a.Tenant}' AND ended_at IS NULL RETURNING ''");
        var second = (await RowsAsync("postgres", null, $"SELECT id::text FROM platform.support_visits WHERE tenant_id = '{a.Tenant}' AND ended_at IS NULL"))[0];
        (await RowsAsync("tm_portal", a.Tenant, $"SELECT platform.answer_visit('{second}', gen_random_uuid(), true)::text")).ShouldBe(["false"], "too late to allow");
        await handler.RequestVisitAsync(Me, a.Account, "third time");
    }

    [Theory]
    [InlineData("SELECT count(*)::text FROM reporting.customers")]
    [InlineData("SELECT count(customer_id)::text FROM reporting.sales")]
    [InlineData("SELECT count(user_id)::text FROM reporting.sales")]
    [InlineData("SELECT count(*)::text FROM sync.master_records")]
    [InlineData("SELECT count(payload)::text FROM sync.sync_inbox")]
    [InlineData("SELECT count(description)::text FROM reporting.expenses")]
    [InlineData("SELECT count(*)::text FROM portal.\"AspNetUsers\"")]
    [InlineData("SELECT count(*)::text FROM platform.support_visits")]
    [InlineData("UPDATE reporting.sales SET total = 0")]
    [InlineData("SET ROLE tm_portal")]
    public async Task An_open_visit_still_hides_people_and_uploads_and_changes_nothing(string sql)
    {
        var a = await ClientAsync();
        await RowsAsync("tm_portal", a.Tenant, $"SELECT platform.answer_visit('{a.Visit}', gen_random_uuid(), true)::text");
        await RefusedAsync("tm_visit", a.Tenant, sql);
    }

    [Fact]
    public async Task Clients_get_the_next_number_and_a_trial_becomes_a_paid_plan()
    {
        await using var services = Provider();
        await using var scope = services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ProviderClientsHandler>();
        var store = scope.ServiceProvider.GetRequiredService<IProviderStore>();
        var email = Guid.NewGuid().ToString("N") + "@example.com";
        var (first, one) = await handler.AddAsync(Me, New(email, "TRIAL", PlanFeatures.Food));
        (await Should.ThrowAsync<ProviderException>(() => handler.AddAsync(Me, New(email.ToUpperInvariant(), "PAID", PlanFeatures.Store)))).Message.ShouldContain("already");
        var (second, two) = await handler.AddAsync(Me, New("x" + email, "PAID", PlanFeatures.Store));
        two.ShouldBe(one + 1);

        var client = (await store.ClientAsync(first))!;
        client.Number.ShouldBe(one.ToString("D4", System.Globalization.CultureInfo.InvariantCulture));
        (client.IsTrial, client.Name, client.StoreLimit, client.HasOwner).ShouldBe((true, "Test store", 1, false));
        ProviderClientsHandler.StateOf(client, DateTimeOffset.UtcNow).ShouldBe(ClientState.Waiting);
        var modules = (await handler.ModulesAsync(client)).Where(m => m.On).Select(m => m.Module);
        modules.ShouldBe([PlanFeatures.Food]); // store selling is in every plan, so it was taken out

        // As if their first device was linked 20 days ago.
        await RowsAsync("postgres", null, $"UPDATE platform.accounts SET started_at = now() - interval '20 days', ends_at = now() + interval '10 days' WHERE id = '{first}' RETURNING ''");
        ProviderClientsHandler.StateOf((await store.ClientAsync(first))!, DateTimeOffset.UtcNow).ShouldBe(ClientState.EndingSoon);
        await handler.ExtendAsync(Me, first, 30, (await store.ClientAsync(first))!.EndsAt);
        ProviderClientsHandler.StateOf((await store.ClientAsync(first))!, DateTimeOffset.UtcNow).ShouldBe(ClientState.Trial);
        await handler.SetServiceAsync(Me, first, new("PAID", null, 2, 3));
        client = (await store.ClientAsync(first))!;
        (client.PlanCode, client.StoreLimit, client.DeviceLimit, client.EndsAt).ShouldBe(("PAID", 2, 3, null));

        await handler.SetSuspendedAsync(Me, first, true, "not paid");
        (await store.ClientAsync(first))!.Suspended.ShouldBeTrue();
        (await store.ClientAsync(second))!.Suspended.ShouldBeFalse();

        var log = await store.ActivityAsync(client.Number, 50);
        log.Select(l => l.Action).ShouldBe(["provider.suspended", "provider.service_changed", "provider.extended", "provider.client_added"]);
        (await store.NotesAsync(first)).Phone.ShouldBe("0917");
        log.ShouldAllBe(l => !l.Detail.Contains("0917"));
    }

    [Fact]
    public async Task Modules_keep_a_way_of_selling_and_a_change_without_its_log_line_does_not_happen()
    {
        await using var services = Provider();
        await using var scope = services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ProviderClientsHandler>();
        var store = scope.ServiceProvider.GetRequiredService<IProviderStore>();
        var (id, _) = await handler.AddAsync(Me, New(Guid.NewGuid().ToString("N") + "@example.com", "TRIAL", PlanFeatures.Store));
        await Should.ThrowAsync<ProviderException>(() => handler.SetModulesAsync(Me, id, [PlanFeatures.Recipes], new Dictionary<string, DateTimeOffset?>()));
        var until = DateTimeOffset.UtcNow.AddDays(30);
        await handler.SetModulesAsync(Me, id, [PlanFeatures.Store, PlanFeatures.FastFood], new Dictionary<string, DateTimeOffset?> { [PlanFeatures.FastFood] = until });
        var fast = (await handler.ModulesAsync((await store.ClientAsync(id))!)).Single(m => m.Module == PlanFeatures.FastFood);
        (fast.On, fast.InPlan).ShouldBe((true, false));
        fast.EndsAt!.Value.ShouldBe(until, TimeSpan.FromSeconds(1));

        await Should.ThrowAsync<InvalidOperationException>(() => store.ExecuteAsync(async ct =>
        {
            await store.SetSuspendedAsync(id, true, ct);
            throw new InvalidOperationException("the log line failed");
        }));
        (await store.ClientAsync(id))!.Suspended.ShouldBeFalse();
    }

    [Fact]
    public async Task A_link_is_shown_only_for_a_client_with_nothing_behind_it()
    {
        await using var services = Provider();
        await using var scope = services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ProviderClientsHandler>();
        var store = scope.ServiceProvider.GetRequiredService<IProviderStore>();
        var email = Guid.NewGuid().ToString("N") + "@example.com";
        var (id, _) = await handler.AddAsync(Me, New(email, "PAID", PlanFeatures.Store));
        var code = (await handler.InviteAsync(Me, id))!;
        code.Length.ShouldBeGreaterThan(40);
        (await RowsAsync("postgres", null, $"SELECT code_hash FROM portal.owner_invites WHERE account_id = '{id}'")).ShouldNotContain(code);

        // Once there are records, the same button only makes the owner's portal email a link.
        var tenant = Guid.CreateVersion7();
        await RowsAsync("postgres", null, $"INSERT INTO platform.tenants (id, code, name, status, is_linked_to_cloud, created_at, updated_at, row_version) VALUES ('{tenant}', '{tenant:N}'::varchar(20), 'T', 'Active', true, now(), now(), 1) RETURNING ''");
        await RowsAsync("postgres", null, $"UPDATE platform.accounts SET tenant_id = '{tenant}' WHERE id = '{id}' RETURNING ''");
        (await store.InviteNewOwnerAsync(Guid.CreateVersion7(), id, "x", new string('h', 43))).ShouldBeFalse();
        (await handler.InviteAsync(Me, id)).ShouldBeNull();
        (await RowsAsync("postgres", null, $"SELECT by_email::text || (code_hash IS NULL)::text FROM portal.owner_invites WHERE account_id = '{id}' AND closed_at IS NULL")).ShouldBe(["truetrue"]);
        (await store.InvitesAsync(id)).Single().Email.ShouldBe(email);
    }

    [Fact]
    public async Task Stopping_a_way_of_selling_is_refused_by_the_database_and_clients_can_not_touch_the_switch()
    {
        (await Should.ThrowAsync<PostgresException>(() => RowsAsync("tm_provider", null, "SELECT provider.set_feature_stopped('store', true)::text")))
            .MessageText.ShouldContain("way of selling");
        foreach (var role in new[] { "tm_api", "tm_portal" })
        {
            await RefusedAsync(role, null, "INSERT INTO platform.stopped_features (module, stopped_at) VALUES ('credit', now())");
            await RefusedAsync(role, null, "SELECT count(*)::text FROM platform.server_errors");
            await RefusedAsync(role, null, "SELECT provider.set_feature_stopped('credit', true)::text");
        }

        await RefusedAsync("tm_provider", null, "SELECT count(*)::text FROM platform.server_errors");
        await RefusedAsync("tm_provider", null, "SELECT platform.log_error('portal', null, 'x', 'y')::text");
    }

    private static NewClient New(string email, string plan, params string[] modules) =>
        new("Test store", "Owner", email, "0917", "note", new(plan, null, null, null), modules);

    private ServiceProvider Provider() => new ServiceCollection().AddUniversalPosProviderApplication()
        .AddUniversalPosProviderData(fixture.Database.As("tm_provider")).BuildServiceProvider();

    /// <summary>A client with a store, a device, one sale and a request that waits for the owner.</summary>
    private async Task<(Guid Account, Guid Tenant, Guid Visit)> ClientAsync()
    {
        var (account, tenant, visit) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await RowsAsync("postgres", null, $"""
            SET session_replication_role = replica;
            INSERT INTO platform.tenants (id, code, name, status, is_linked_to_cloud, created_at, updated_at, row_version)
                VALUES ('{tenant}', right('{tenant:N}', 12), 'T', 'Active', true, now(), now(), 1);
            INSERT INTO platform.accounts (id, plan_code, status, tenant_id, created_at) VALUES ('{account}', 'PAID', 'Active', '{tenant}', now());
            INSERT INTO organization.branches (id, tenant_id, code, name, time_zone, status, created_at, updated_at, row_version)
                VALUES ('{tenant}', '{tenant}', 'MAIN', 'Main', 'Asia/Manila', 'Active', now(), now(), 1);
            INSERT INTO identity.devices (id, tenant_id, branch_id, device_name, platform, app_version, last_seen_at, created_at, updated_at, row_version)
                VALUES ('{tenant}', '{tenant}', '{tenant}', 'Counter', 'Android', '1', now(), now(), now(), 1);
            INSERT INTO reporting.sales (id, tenant_id, branch_id, device_id, number, occurred_at, gross, discounts, total, vat, line_count, inbox_event_id,
                special_discounts, vat_exemptions, vatable_sales, vat_exempt_sales, zero_rated_sales, cost_total, channel_commission)
                VALUES ('{tenant}', '{tenant}', '{tenant}', '{tenant}', '1', now(), 10, 0, 10, 1, 1, '{tenant}', 0, 0, 9, 0, 0, 5, 0);
            INSERT INTO platform.support_visits (id, tenant_id, reason, requested_by, requested_at, request_ends_at)
                VALUES ('{visit}', '{tenant}', 'why', 'Provider', now(), now() + interval '3 days');
            SELECT ''
            """);
        return (account, tenant, visit);
    }

    private async Task RefusedAsync(string role, Guid? tenant, string sql) =>
        (await Should.ThrowAsync<PostgresException>(() => RowsAsync(role, tenant, sql), sql)).SqlState
            .ShouldBeOneOf(PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.ReadOnlySqlTransaction);

    private async Task<List<string>> RowsAsync(string role, Guid? tenant, string sql)
    {
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(role == "postgres" ? fixture.Database.ConnectionString : fixture.Database.As(role)) { Pooling = false }.ConnectionString);
        await conn.OpenAsync();
        if (tenant is { } t)
        {
            await using var set = new NpgsqlCommand($"SELECT set_config('tm.tenant_id', '{t}', false)", conn);
            await set.ExecuteNonQueryAsync();
        }

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        do
        {
            while (await r.ReadAsync())
            {
                rows.Add(r.GetString(0));
            }
        }
        while (await r.NextResultAsync());

        return rows;
    }
}
