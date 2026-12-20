using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Tests;

public class ReceivePushBatchTests
{
    private sealed class InMemoryInbox : ISyncInboxStore
    {
        public Dictionary<Guid, InboxEvent> Events { get; } = [];

        public Task<bool> TryAddAsync(InboxEvent inboxEvent, CancellationToken cancellationToken = default) =>
            Task.FromResult(Events.TryAdd(inboxEvent.EventId, inboxEvent));
    }

    [Fact]
    public async Task Same_batch_twice_stores_each_event_once()
    {
        var inbox = new InMemoryInbox();
        var handler = new ReceivePushBatchHandler(inbox, new GuidV7Generator(),
            new FixedClock(DateTimeOffset.UnixEpoch));
        var payload = JsonDocument.Parse("""{"name":"x"}""").RootElement;
        var events = Enumerable.Range(0, 3)
            .Select(_ => new SyncEventDto(Guid.CreateVersion7(), "t", "a", Guid.CreateVersion7(), 1, DateTimeOffset.UtcNow, payload))
            .ToList();
        var request = new PushBatchRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), events);

        var first = await handler.HandleAsync(request.DeviceId, request);
        var second = await handler.HandleAsync(request.DeviceId, request);

        inbox.Events.Count.ShouldBe(3);
        first.Results.ShouldAllBe(r => r.Status == SyncAckStatus.Accepted);
        second.Results.ShouldAllBe(r => r.Status == SyncAckStatus.Duplicate);
    }
}
