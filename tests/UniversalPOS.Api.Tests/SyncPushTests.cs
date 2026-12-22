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
}
