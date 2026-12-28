using System.Globalization;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Infrastructure.Cloud;

/// <summary>Device side of the shared stock (docs/SPRINT-20.md). Token from <see cref="DeviceAuthHandler"/>.</summary>
public sealed class CloudStockClient(HttpClient http) : ICloudStockApi, ILastPieceDecider
{
    /// <summary>Longer than the server keeps a question open (20 seconds).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40);

    public Task<StockPullResponse> PullAsync(long after, int max, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<StockPullResponse>(http, HttpMethod.Get,
            string.Create(CultureInfo.InvariantCulture, $"api/sync/pull/stock?after={after}&max={max}"), null, cancellationToken);

    public Task<StockTotalsResponse> TotalsAsync(CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<StockTotalsResponse>(http, HttpMethod.Get, "api/sync/pull/stock/totals", null, cancellationToken);

    public Task<StoreTillsResponse> TillsAsync(CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<StoreTillsResponse>(http, HttpMethod.Get, "api/sync/tills", null, cancellationToken);

    public Task<ChangesResponse> WaitForChangesAsync(string? token, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<ChangesResponse>(http, HttpMethod.Get, "api/sync/changes?token=" + Uri.EscapeDataString(token ?? string.Empty), null, cancellationToken);

    public Task<StockHoldResponse> HoldAsync(StockHoldRequest request, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<StockHoldResponse>(http, HttpMethod.Put, "api/sync/holds", request, cancellationToken);

    public Task<LastPieceRules> SetRulesAsync(SetLastPieceRulesRequest request, CancellationToken cancellationToken = default) =>
        CloudRequests.SendAsync<LastPieceRules>(http, HttpMethod.Put, "api/sync/last-piece", request, cancellationToken);
}
