using System.Collections.Concurrent;
using UniversalPOS.Cloud.Api.SelfOrdering;
using UniversalPOS.Contracts.SelfOrdering;
using UniversalPOS.Contracts.StoreOrders;

namespace UniversalPOS.Cloud.Api.StoreOrders;

/// <summary>
/// Passes customers' calls to the counter of a branch that gets its QR orders (docs/SPRINT-48.md), in memory like the food menu's <see cref="PhoneRelay"/>, and apart
/// from it. Which counter is asked comes from the server's own records, never from a customer's link, so there is no code to compare.
/// </summary>
public sealed class StoreOrderRelay : IDisposable
{
    private const string NoCode = "store";
    private readonly PhoneRelay _relay = new();
    private readonly ConcurrentDictionary<Guid, bool> _paused = new();

    public Task<TillPollResponse> PollAsync(Guid deviceId, StoreTillPollRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        _paused[deviceId] = request.Paused;
        return _relay.PollAsync(deviceId, new TillPollRequest(NoCode, request.Answers), ct);
    }

    /// <summary>The counter is online with the app open, and the cashier takes new orders.</summary>
    public bool TakesOrders(Guid deviceId) => _relay.IsConnected(deviceId) && !_paused.GetValueOrDefault(deviceId);

    public Task<PhoneAnswerDto?> AskAsync(Guid deviceId, string method, string path, string phone, string address, byte[]? body, CancellationToken ct) =>
        _relay.AskAsync(deviceId, NoCode, method, path, phone, address, body, ct);

    public void Dispose() => _relay.Dispose();
}
