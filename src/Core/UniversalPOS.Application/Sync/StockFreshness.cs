using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;

namespace UniversalPOS.Application.Sync;

/// <param name="IsLinked">False: this device is on its own, there is nothing to be up to date with.</param>
/// <param name="UpdatedAt">When this device last had all stock changes of the store the server knew; null = never.</param>
public sealed record StockFreshness(bool IsLinked, DateTimeOffset? UpdatedAt);

/// <summary>How current the shared stock is, and whether it is a good moment to count (docs/SPRINT-20.md).</summary>
public sealed class StockFreshnessHandler(
    IAuthorizationService authorization,
    IAppSettingsRepository settings,
    IDeviceCredentialVault vault,
    IOutboxSender outbox,
    ISharedStockStore stock,
    StockSyncState state,
    IClock clock,
    ICloudStockApi? cloud = null)
{
    /// <summary>Another till that has not been in touch for this long may hold sales nobody else knows.</summary>
    public static readonly TimeSpan TillSilent = TimeSpan.FromMinutes(5);

    /// <summary>Nobody waits longer than this for the answer; then it counts as offline.</summary>
    private static readonly TimeSpan LongestAsk = TimeSpan.FromSeconds(8);

    /// <summary>The first version that shares stock; an older till still counts only for itself.</summary>
    public static readonly Version FirstSharing = new(0, 34, 0);

    public async Task<StockFreshness> GetAsync(CancellationToken cancellationToken = default)
    {
        authorization.RequireSignedIn();
        if (await vault.GetAsync(cancellationToken) is null)
        {
            return new StockFreshness(false, null);
        }

        var saved = DateTimeOffset.TryParse(await settings.GetAsync(AppSettingKeys.StockUpdatedAt, cancellationToken), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at) ? at.ToUniversalTime() : (DateTimeOffset?)null;
        return new StockFreshness(true, saved is null ? null : state.UpToDateAt is { } live && live > saved ? live : saved);
    }

    /// <summary>
    /// What makes a count now unreliable, in plain sentences; empty when it is fine. A count records the difference with the stock shown
    /// here, so a sale another till has not sent yet would be taken off twice.
    /// </summary>
    public async Task<IReadOnlyList<string>> BeforeCountAsync(CancellationToken cancellationToken = default)
    {
        authorization.RequireSignedIn();
        if (await vault.GetAsync(cancellationToken) is null || cloud is null)
        {
            return [];
        }

        var problems = new List<string>();
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(LongestAsk);
            var tills = await cloud.TillsAsync(limit.Token);
            foreach (var till in tills.Tills)
            {
                if (!Shares(till.AppVersion))
                {
                    problems.Add($"{till.Name} has an older app version that does not share stock yet. Update it first.");
                }
                else if (till.LastSeenAt is not { } seen || tills.Now - seen > TillSilent)
                {
                    problems.Add($"{till.Name} is not online now, so its latest sales may be missing here. Open the app on it and check its internet.");
                }
            }

            if (await outbox.SummaryAsync(cancellationToken) is { Pending: > 0 } waiting)
            {
                problems.Add($"{waiting.Pending:N0} record(s) of this device are still being uploaded.");
            }

            if (await stock.CountWaitingAsync(cancellationToken) is > 0 and var missing)
            {
                problems.Add($"{missing:N0} stock change(s) from other counters wait for their product. Open Sync and tap Sync now.");
            }

            if (tills.Tills.Count > 0 && ((await GetAsync(cancellationToken)).UpdatedAt is not { } updated || clock.UtcNow - updated > TillSilent))
            {
                problems.Add("The stock on this device is not up to date. Open Sync and tap Sync now.");
            }
        }
        catch (CloudRequestException ex) when (ex.StatusCode == 404)
        {
            return []; // a server from before shared stock: every till counts for itself, as before
        }
        catch (CloudRequestException)
        {
            problems.Add("This device is offline. If the branch has another counter, its latest sales may be missing here.");
        }

        return problems;
    }

    private static bool Shares(string? version) =>
        Version.TryParse((version ?? string.Empty).Split('-', '+', ' ')[0], out var v) && new Version(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0)) >= FirstSharing;
}
