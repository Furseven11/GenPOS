using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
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
    private async Task<(HttpClient Client, Guid DeviceId)> EnrolledClientAsync()
    {
        using var device = new TestDevice(factory);
        var code = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.LinkBusiness);
        var enrolled = await device.EnrolAsync(code, TestDevice.NewBusiness());
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", enrolled.Tokens.AccessToken);
        return (client, enrolled.DeviceId);
    }

    [Fact]
    public async Task Same_batch_twice_creates_one_inbox_row_per_event()
    {
        var (client, deviceId) = await EnrolledClientAsync();
        using var _ = client;
        var batch = NewBatch(3, deviceId);

        var first = await client.PostAsJsonAsync("/api/sync/push", batch);
        var second = await client.PostAsJsonAsync("/api/sync/push", batch);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await first.Content.ReadFromJsonAsync<PushBatchResponse>())!.Results.ShouldAllBe(r => r.Status == SyncAckStatus.Accepted);
        (await second.Content.ReadFromJsonAsync<PushBatchResponse>())!.Results.ShouldAllBe(r => r.Status == SyncAckStatus.Duplicate);

        (await CountInboxRowsAsync(batch.Events.Select(e => e.EventId))).ShouldBe(3);
    }

    [Fact]
    public async Task Concurrent_duplicate_batches_still_store_each_event_once()
    {
        var (client, deviceId) = await EnrolledClientAsync();
        using var _ = client;
        var batch = NewBatch(5, deviceId);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.PostAsJsonAsync("/api/sync/push", batch)));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK);
        (await CountInboxRowsAsync(batch.Events.Select(e => e.EventId))).ShouldBe(5);
    }

    [Fact]
    public async Task Invalid_batch_is_rejected_with_problem_details()
    {
        var (client, _) = await EnrolledClientAsync();
        using var c = client;
        var response = await client.PostAsJsonAsync("/api/sync/push", new PushBatchRequest(Guid.Empty, Guid.Empty, []));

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
        var (client, _) = await EnrolledClientAsync();
        using var c = client;
        var batch = NewBatch(1, Guid.CreateVersion7());
        var response = await client.PostAsJsonAsync("/api/sync/push", batch);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await CountInboxRowsAsync(batch.Events.Select(e => e.EventId))).ShouldBe(0);
    }
}
