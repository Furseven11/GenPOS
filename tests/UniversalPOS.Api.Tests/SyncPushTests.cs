using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class SyncPushTests(ApiFactory factory)
{
    private static PushBatchRequest NewBatch(int events, Guid deviceId)
    {
        var payload = JsonDocument.Parse("""{"name":"Main Store"}""").RootElement.Clone();
        return new PushBatchRequest(
            Guid.CreateVersion7(),
            deviceId,
            Enumerable.Range(0, events)
                .Select(_ => new SyncEventDto(Guid.CreateVersion7(), "organization.branch.created", "branch",
                    Guid.CreateVersion7(), 1, DateTimeOffset.UtcNow, payload))
                .ToList());
    }

    private async Task<long> CountInboxRowsAsync(IEnumerable<Guid> eventIds)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT COUNT(*) FROM sync.sync_inbox WHERE event_id = ANY(@ids)", conn);
        cmd.Parameters.AddWithValue("ids", eventIds.ToArray());
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>An enrolled device and an HTTP client carrying its access token.</summary>
    private async Task<(HttpClient Client, Guid DeviceId, TestDevice Device)> EnrolledClientAsync(BusinessSnapshotDto? business = null)
    {
        var device = new TestDevice(factory);
        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        var enrolled = await device.EnrolAsync(code, business ?? TestDevice.NewBusiness());
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Tokens.AccessToken);
        return (client, enrolled.DeviceId, device);
    }

    [Fact]
    public async Task Upload_keeps_the_device_app_version_current_for_the_portal()
    {
        var (client, deviceId, device) = await EnrolledClientAsync();
        using var _ = client;
        using var __ = device;

        (await device.PushAsync(client, NewBatch(1, deviceId) with { AppVersion = "0.21.0.22" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AppVersionAsync(deviceId)).ShouldBe("0.21.0.22");

        // Older apps send none, and odd text is ignored: the last good version stays.
        (await device.PushAsync(client, NewBatch(1, deviceId))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await device.PushAsync(client, NewBatch(1, deviceId) with { AppVersion = "<script>" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AppVersionAsync(deviceId)).ShouldBe("0.21.0.22");
    }

    [Fact]
    public async Task A_device_with_nothing_to_upload_still_shows_its_contact_and_version()
    {
        var (client, deviceId, device) = await EnrolledClientAsync();
        using var _ = client;
        using var __ = device;
        var before = await AppVersionAsync(deviceId);
        await SetLastSeenAsync(deviceId, DateTimeOffset.UtcNow.AddDays(-2));

        // Apps up to 0.33.4 don't say their version here: the contact counts, the version stays.
        (await client.GetAsync(new Uri("/api/sync/pull", UriKind.Relative))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await LastSeenAsync(deviceId)).ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
        (await AppVersionAsync(deviceId)).ShouldBe(before);

        // An updated app shows its new version at once, also right after the last contact.
        client.DefaultRequestHeaders.Add(DeviceSigning.AppVersionHeader, "0.33.5.43");
        (await client.GetAsync(new Uri("/api/sync/pull", UriKind.Relative))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AppVersionAsync(deviceId)).ShouldBe("0.33.5.43");
    }

    private async Task SetLastSeenAsync(Guid deviceId, DateTimeOffset at)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("UPDATE identity.devices SET last_seen_at = @at WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("at", at);
        cmd.Parameters.AddWithValue("id", deviceId);
        (await cmd.ExecuteNonQueryAsync()).ShouldBe(1);
    }

    private async Task<DateTimeOffset> LastSeenAsync(Guid deviceId)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT last_seen_at FROM identity.devices WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("id", deviceId);
        return new DateTimeOffset((DateTime)(await cmd.ExecuteScalarAsync())!);
    }

    private async Task<string> AppVersionAsync(Guid deviceId)
    {
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT app_version FROM identity.devices WHERE id = @id", conn);
        cmd.Parameters.AddWithValue("id", deviceId);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Same_batch_twice_creates_one_inbox_row_per_event()
    {
        var (client, deviceId, device) = await EnrolledClientAsync();
        using var _ = client;
        using var __ = device;
        var batch = NewBatch(3, deviceId);

        var first = await device.PushAsync(client, batch);
        var second = await device.PushAsync(client, batch);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await first.Content.ReadFromJsonAsync<PushBatchResponse>())!.Results.ShouldAllBe(r => r.Status == SyncAckStatus.Accepted);
        (await second.Content.ReadFromJsonAsync<PushBatchResponse>())!.Results.ShouldAllBe(r => r.Status == SyncAckStatus.Duplicate);

        (await CountInboxRowsAsync(batch.Events.Select(e => e.EventId))).ShouldBe(3);
    }

    [Fact]
    public async Task Concurrent_duplicate_batches_still_store_each_event_once()
    {
        var (client, deviceId, device) = await EnrolledClientAsync();
        using var _ = client;
        using var __ = device;
        var batch = NewBatch(5, deviceId);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => device.PushAsync(client, batch)));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK);
        (await CountInboxRowsAsync(batch.Events.Select(e => e.EventId))).ShouldBe(5);
    }

    [Fact]
    public async Task Invalid_batch_is_rejected_with_problem_details()
    {
        var (client, _, device) = await EnrolledClientAsync();
        using var c = client;
        using var d = device;
        var response = await device.PushAsync(client, new PushBatchRequest(Guid.Empty, Guid.Empty, []));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Push_without_a_device_token_is_refused()
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/sync/push", NewBatch(1, Guid.CreateVersion7()));
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Push_with_a_forged_token_is_refused()
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "eyJhbGciOiJub25lIn0.eyJzdWIiOiJ4In0.");
        var response = await client.PostAsJsonAsync("/api/sync/push", NewBatch(1, Guid.CreateVersion7()));
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Device_cannot_push_as_another_device()
    {
        var (client, _, device) = await EnrolledClientAsync();
        using var c = client;
        using var d = device;
        var batch = NewBatch(1, Guid.CreateVersion7());
        var response = await device.PushAsync(client, batch);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CountInboxRowsAsync(batch.Events.Select(e => e.EventId))).ShouldBe(0);
    }

    [Fact]
    public async Task Unsigned_or_wrongly_signed_batch_is_refused()
    {
        var (client, deviceId, device) = await EnrolledClientAsync();
        using var c = client;
        using var d = device;
        using var other = new TestDevice(factory);
        await other.Keys.CreateKeyAsync();
        var batch = NewBatch(1, deviceId);

        // A valid token alone is not enough: no signature, or one by another key, is refused.
        (await client.PostAsJsonAsync("/api/sync/push", batch)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var body = JsonSerializer.SerializeToUtf8Bytes(batch, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var forged = Convert.ToBase64String(await other.Keys.SignAsync(UniversalPOS.Contracts.Devices.DeviceSigning.PushPayload(body)));
        (await device.PushAsync(client, batch, forged)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await CountInboxRowsAsync(batch.Events.Select(e => e.EventId))).ShouldBe(0);
    }

    [Fact]
    public async Task Sales_become_cloud_rows_and_records_from_another_account_are_parked()
    {
        var business = TestDevice.NewBusiness();
        var (client, deviceId, device) = await EnrolledClientAsync(business);
        using var c = client;
        using var d = device;
        var saleId = Guid.CreateVersion7();
        JsonElement Json(object o) => JsonSerializer.SerializeToElement(o, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var sale = new SyncEventDto(Guid.CreateVersion7(), "sales.sale.completed", "sale", saleId, 1, DateTimeOffset.UtcNow,
            Json(new { id = saleId, tenantId = business.TenantId, branchId = business.BranchId, deviceId, number = "S-000001",
                occurredAt = DateTimeOffset.UtcNow, gross = 120m, lineDiscounts = 10m, saleDiscount = 0m, total = 110m, vat = 11.79m,
                orderType = "None", lines = new[] { new { lineNumber = 1 }, new { lineNumber = 2 } } }));
        var voided = new SyncEventDto(Guid.CreateVersion7(), "sales.sale.voided", "sale_void", Guid.CreateVersion7(), 1, DateTimeOffset.UtcNow,
            Json(new { tenantId = business.TenantId, branchId = business.BranchId, saleId, seriesNumber = "V-000001", occurredAt = DateTimeOffset.UtcNow }));
        var foreign = new SyncEventDto(Guid.CreateVersion7(), "sales.sale.completed", "sale", Guid.CreateVersion7(), 1, DateTimeOffset.UtcNow,
            Json(new { id = Guid.CreateVersion7(), tenantId = Guid.CreateVersion7(), number = "X", total = 1m }));

        (await device.PushAsync(client, new PushBatchRequest(Guid.CreateVersion7(), deviceId, [sale, voided, foreign]))).StatusCode
            .ShouldBe(HttpStatusCode.OK);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Sync.SyncInboxProcessor>().RunOnceAsync();
            await scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Sync.SyncInboxProcessor>().RunOnceAsync(); // again: no change
        }

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using (var cmd = new NpgsqlCommand("SELECT total, discounts, line_count, void_number, tenant_id FROM reporting.sales WHERE id = @id", conn))
        {
            cmd.Parameters.AddWithValue("id", saleId);
            await using var r = await cmd.ExecuteReaderAsync();
            (await r.ReadAsync()).ShouldBeTrue();
            r.GetDecimal(0).ShouldBe(110m);
            r.GetDecimal(1).ShouldBe(10m);
            r.GetInt32(2).ShouldBe(2);
            r.GetString(3).ShouldBe("V-000001");
            r.GetGuid(4).ShouldBe(business.TenantId);
        }

        await using (var cmd = new NpgsqlCommand("SELECT processing_status, error FROM sync.sync_inbox WHERE event_id = @id", conn))
        {
            cmd.Parameters.AddWithValue("id", foreign.EventId);
            await using var r = await cmd.ExecuteReaderAsync();
            (await r.ReadAsync()).ShouldBeTrue();
            r.GetString(0).ShouldBe("parked");
            r.GetString(1).ShouldContain("another account");
        }
    }

    [Fact]
    public async Task Transfer_records_from_the_wrong_store_and_stores_over_the_plan_are_set_aside()
    {
        var business = TestDevice.NewBusiness();
        var device = new TestDevice(factory) { HardwareHash = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) };
        using var d = device;
        var enrolled = await device.EnrolAsync(await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness, plan: "TRIAL"), business);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Tokens.AccessToken);
        var (t, b, me, other, now) = (business.TenantId, business.BranchId, enrolled.DeviceId, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        SyncEventDto Event(string type, Guid id, object payload) => new(Guid.CreateVersion7(), type, "x", id, 1, now,
            JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        object Sent(Guid id, Guid from, Guid to) => new
        {
            id, tenantId = t, branchId = from, deviceId = me, toBranchId = to, fromStoreName = "Main", toStoreName = "B2", number = "TRF-1", sentAt = now,
            sentBy = Guid.CreateVersion7(), lines = new[] { new { lineNumber = 1, productId = Guid.CreateVersion7(), sku = "R", productName = "Rice",
                unitId = Guid.CreateVersion7(), unitCode = "KG", unitSize = 1, baseUnitCode = "KG", quantityInBase = 5, unitCost = 10 } },
        };
        object Entry(Guid id, Guid transfer, string type) => new
        {
            id, transferId = transfer, tenantId = t, branchId = b, deviceId = me, type, moreComing = false, occurredAt = now, userId = Guid.CreateVersion7(),
            lines = new[] { new { lineNumber = 1, quantityInBase = 5 } },
        };

        var good = Guid.CreateVersion7();
        var receipt = Guid.CreateVersion7();
        var events = new[]
        {
            Event("organization.branch.created", other, new { id = other, tenantId = t, code = "B2", name = "Branch 2", rowVersion = 1 }), // the trial is for 1 store
            Event("inventory.transfer.sent", good, Sent(good, b, other)),
            Event("inventory.transfer.sent", Guid.CreateVersion7(), Sent(Guid.CreateVersion7(), b, b)),                                   // to itself
            Event("inventory.transfer.entry", good, Entry(receipt, good, "Receipt")),                                                    // the sender can't receive
            Event("inventory.transfer.entry", good, Entry(Guid.CreateVersion7(), Guid.CreateVersion7(), "Receipt")),                     // unknown transfer
        };
        (await device.PushAsync(client, new PushBatchRequest(Guid.CreateVersion7(), me, events))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Sync.SyncInboxProcessor>().RunOnceAsync();
        }

        var results = new Dictionary<Guid, string>();
        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT event_id, processing_status || ' ' || coalesce(error, '') FROM sync.sync_inbox WHERE tenant_id = @t", conn);
        cmd.Parameters.AddWithValue("t", t);
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                results[r.GetGuid(0)] = r.GetString(1);
            }
        }

        results[events[0].EventId].ShouldContain("1 branch");
        results[events[1].EventId].ShouldStartWith("processed");
        results[events[2].EventId].ShouldStartWith("parked");
        results[events[3].EventId].ShouldContain("Only the receiving branch");
        results[events[4].EventId].ShouldContain("was not received");

        // The download shows this store its own transfer; cancelling one the server doesn't know is "not found".
        var page = await client.GetFromJsonAsync<PullResponse>("/api/sync/pull/transfers?after=0");
        page!.Changes.Single().Id.ShouldBe(good);
        (await client.PostAsJsonAsync($"/api/sync/transfers/{Guid.CreateVersion7()}/cancel", new CancelTransferRequest(Guid.CreateVersion7(), now, Guid.CreateVersion7(), "x")))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/sync/pull/transfers")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Portal_report_records_are_filed_once_and_master_data_keeps_the_newest_version()
    {
        var business = TestDevice.NewBusiness();
        var (client, deviceId, device) = await EnrolledClientAsync(business);
        using var c = client;
        using var d = device;
        var t = business.TenantId;
        var b = business.BranchId;
        var now = DateTimeOffset.UtcNow;
        JsonElement Json(object o) => JsonSerializer.SerializeToElement(o, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        SyncEventDto Event(string type, Guid id, object payload) => new(Guid.CreateVersion7(), type, "x", id, 1, now, Json(payload));

        var productId = Guid.CreateVersion7();
        var saleId = Guid.CreateVersion7();
        var customerId = Guid.CreateVersion7();
        var serviceId = Guid.CreateVersion7();
        var expenseId = Guid.CreateVersion7();
        var events = new List<SyncEventDto>
        {
            Event("catalog.product.created", productId, new { id = productId, tenantId = t, sku = "000001", name = "Rice 25kg", type = "Stock", isActive = true, rowVersion = 2 }),
            // An older version arriving later does not win.
            Event("catalog.product.updated", productId, new { id = productId, tenantId = t, sku = "000001", name = "OLD NAME", type = "Stock", isActive = true, rowVersion = 1 }),
            Event("inventory.document.posted", Guid.CreateVersion7(), new { tenantId = t, branchId = b, type = "Receipt", number = "RCV-1",
                movements = new[] { new { id = Guid.CreateVersion7(), productId, type = "Receipt", quantityDelta = 10m, unitCost = 50m, occurredAt = now } } }),
            Event("inventory.reorder_level.set", productId, new { branchId = b, productId, reorderLevel = 9m, rowVersion = 1 }),
            Event("sales.sale.completed", saleId, new
            {
                id = saleId, tenantId = t, branchId = b, deviceId, number = "S-1", occurredAt = now, gross = 200m, lineDiscounts = 0m, saleDiscount = 0m,
                specialDiscounts = 0m, total = 200m, vat = 21.43m, vatableSales = 178.57m, orderType = "TakeOut", orderCode = "A12", guestCount = 2, customerId,
                channelName = "Foodpanda", channelCommission = 20m,
                lines = new[] { new { lineNumber = 1, productId, sku = "000001", name = "Rice 25kg", quantityInBase = 2m, net = 200m, vat = 21.43m, costAmount = 100m } },
                payments = new[] { new { lineNumber = 1, methodCode = "CASH", methodName = "Cash", amount = 150m }, new { lineNumber = 2, methodCode = "ACCOUNT", methodName = "Utang", amount = 50m } },
                movements = new[] { new { id = Guid.CreateVersion7(), productId, type = "Sale", quantityDelta = -2m, unitCost = 50m, occurredAt = now } },
            }),
            Event("sales.return.completed", Guid.CreateVersion7(), new { tenantId = t, branchId = b, saleId, number = "R-1", total = 100m, vat = 10.71m,
                lines = new[] { new { lineNumber = 1, productId, sku = "000001", quantityInBase = 1m, amount = 100m, vat = 10.71m, costAmount = 50m } },
                movements = new[] { new { id = Guid.CreateVersion7(), productId, type = "Return", quantityDelta = 1m, unitCost = 50m, occurredAt = now } } }),
            Event("customers.customer.saved", customerId, new { id = customerId, tenantId = t, code = "C001", name = "Aling Nena", creditLimit = 500m, termsDays = 15, status = "Active", rowVersion = 1 }),
            Event("customers.transaction.posted", Guid.CreateVersion7(), new { id = Guid.CreateVersion7(), tenantId = t, branchId = b, customerId, type = "Charge", amount = 50m, occurredAt = now }),
            Event("service.recorded", serviceId, new { id = serviceId, tenantId = t, branchId = b, deviceId, number = "E-1", kind = "CashIn", providerName = "GCash", amount = 1000m, fee = 20m, commission = 5m, occurredAt = now }),
            Event("service.voided", serviceId, new { id = serviceId, number = "E-1", voidReason = "typo", voidedAt = now }),
            Event("expense.recorded", expenseId, new { id = expenseId, tenantId = t, branchId = b, deviceId, number = "X-1", spentOn = DateOnly.FromDateTime(now.UtcDateTime), categoryName = "Utilities", amount = 300m, paidFrom = "Drawer", occurredAt = now }),
            Event("readings.z.taken", Guid.CreateVersion7(), new { id = Guid.CreateVersion7(), tenantId = t, branchId = b, deviceId, counter = 1, businessDate = DateOnly.FromDateTime(now.UtcDateTime), previousGrandTotal = 0m, presentGrandTotal = 200m, net = 200m, now }),
        };
        (await device.PushAsync(client, new PushBatchRequest(Guid.CreateVersion7(), deviceId, events))).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Sync.SyncInboxProcessor>();
            while (await processor.RunOnceAsync() > 0)
            {
            }
        }

        // Filing the same records a second time (as the upgrade's requeue does) changes nothing.
        await using (var conn = new NpgsqlConnection(factory.ConnectionString))
        {
            await conn.OpenAsync();
            await using var requeue = new NpgsqlCommand(
                "UPDATE sync.sync_inbox SET processing_status = 'pending', processed_at = NULL WHERE source_device_id = @id", conn);
            requeue.Parameters.AddWithValue("id", deviceId);
            (await requeue.ExecuteNonQueryAsync()).ShouldBe(events.Count);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Sync.SyncInboxProcessor>();
            while (await processor.RunOnceAsync() > 0)
            {
            }
        }

        async Task<object?> One(string sql)
        {
            await using var conn = new NpgsqlConnection(factory.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("t", t);
            return await cmd.ExecuteScalarAsync();
        }

        (await One("SELECT COUNT(*) FROM sync.sync_inbox i JOIN identity.devices d ON d.id = i.source_device_id WHERE d.tenant_id = @t AND i.processing_status <> 'processed'"))
            .ShouldBe(0L);
        (await One("SELECT name FROM reporting.products WHERE tenant_id = @t")).ShouldBe("Rice 25kg");
        (await One("SELECT SUM(quantity_delta) FROM reporting.stock_movements WHERE tenant_id = @t")).ShouldBe(9m);
        (await One("SELECT reorder_level FROM reporting.stock_levels WHERE tenant_id = @t")).ShouldBe(9m);
        (await One("SELECT cost_total FROM reporting.sales WHERE tenant_id = @t")).ShouldBe(100m);
        (await One("SELECT channel_name || '/' || guest_count FROM reporting.sales WHERE tenant_id = @t")).ShouldBe("Foodpanda/2");
        (await One("SELECT order_code FROM reporting.sales WHERE tenant_id = @t")).ShouldBe("A12");
        (await One("SELECT SUM(net) FROM reporting.sale_lines WHERE tenant_id = @t")).ShouldBe(200m);
        (await One("SELECT SUM(net) FROM reporting.sale_return_lines WHERE tenant_id = @t")).ShouldBe(100m);
        (await One("SELECT COUNT(*) FROM reporting.sale_payments WHERE tenant_id = @t")).ShouldBe(2L);
        (await One("SELECT cost_total FROM reporting.sale_returns WHERE tenant_id = @t")).ShouldBe(50m);
        (await One("SELECT SUM(amount) FROM reporting.customer_ledger WHERE tenant_id = @t")).ShouldBe(50m);
        (await One("SELECT name FROM reporting.customers WHERE tenant_id = @t")).ShouldBe("Aling Nena");
        (await One("SELECT voided_at IS NOT NULL FROM reporting.services WHERE tenant_id = @t")).ShouldBe(true);
        (await One("SELECT amount FROM reporting.expenses WHERE tenant_id = @t")).ShouldBe(300m);
        (await One("SELECT present_grand_total FROM reporting.z_readings WHERE tenant_id = @t")).ShouldBe(200m);
    }

    [Fact]
    public async Task Master_data_is_handed_out_per_business_and_a_lost_edit_is_logged_while_the_server_copy_wins()
    {
        var business = TestDevice.NewBusiness();
        var (client, deviceId, device) = await EnrolledClientAsync(business);
        var (otherClient, otherId, otherDevice) = await EnrolledClientAsync();
        using var c = client;
        using var d = device;
        using var oc = otherClient;
        using var od = otherDevice;
        var t = business.TenantId;
        JsonElement Json(object o) => JsonSerializer.SerializeToElement(o, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var productId = Guid.CreateVersion7();
        SyncEventDto Product(long version, string name) => new(Guid.CreateVersion7(), "catalog.product.updated", "product", productId, 1,
            DateTimeOffset.UtcNow, Json(new { id = productId, tenantId = t, sku = "000001", name, type = "Stock", isActive = true, rowVersion = version }));

        async Task ProcessAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<UniversalPOS.Application.Sync.SyncInboxProcessor>();
            while (await processor.RunOnceAsync() > 0)
            {
            }
        }

        // Version 2, then a different edit that also says version 2 (made from version 1 on another counter).
        (await device.PushAsync(client, new PushBatchRequest(Guid.CreateVersion7(), deviceId, [Product(2, "Rice 25kg")]))).EnsureSuccessStatusCode();
        await ProcessAsync();
        (await device.PushAsync(client, new PushBatchRequest(Guid.CreateVersion7(), deviceId, [Product(2, "Rice 50kg")]))).EnsureSuccessStatusCode();
        await ProcessAsync();

        var pulled = (await client.GetFromJsonAsync<PullResponse>("api/sync/pull?after=0"))!;
        var product = pulled.Changes.Single(x => x.Kind == "product" && x.Id == productId);
        product.RowVersion.ShouldBe(3); // above both, so every counter takes the server's copy
        product.Payload.GetProperty("name").GetString().ShouldBe("Rice 25kg");
        pulled.HasMore.ShouldBeFalse();
        (await client.GetFromJsonAsync<PullResponse>($"api/sync/pull?after={pulled.Cursor}"))!.Changes.ShouldBeEmpty();

        await using (var conn = new NpgsqlConnection(factory.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand("SELECT device_payload->>'name' FROM sync.master_conflicts WHERE record_id = @id", conn);
            cmd.Parameters.AddWithValue("id", productId);
            (await cmd.ExecuteScalarAsync()).ShouldBe("Rice 50kg");
        }

        // Another business sees none of it, and a pull without a device token is refused.
        (await otherClient.GetFromJsonAsync<PullResponse>("api/sync/pull?after=0"))!.Changes.ShouldNotContain(x => x.Id == productId);
        (await factory.CreateClient().GetAsync("api/sync/pull?after=0")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
