using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Sync;

/// <summary>This device's stock and the server's did not agree; put right by downloading again. Only the name of it is reported.</summary>
public sealed class StockTotalsDifferException() : Exception("The stock on this device was not the same as on the server.");

/// <summary>
/// Downloads the store's stock changes (docs/SPRINT-20.md). Saved in small steps that let sales go first; the place in the list is
/// saved with the last step of a page, so a download that breaks off is repeated and what is already here is skipped.
/// </summary>
internal static class SharedStockRunner
{
    public const string Stream = "stock";
    public const int PageSize = 500;
    public const int MaxPagesPerRun = 20;
    public const int StepSize = 50;

    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    /// <returns>More = there are further pages for a next run.</returns>
    public static async Task<(int Pulled, bool More, string? Error)> RunAsync(IServiceScopeFactory scopes, ICloudStockApi api, Guid tenantId, Guid branchId,
        IClock clock, StockSyncState state, CancellationToken ct)
    {
        try
        {
            var cursor = await ReadAsync(scopes, s => s.CursorAsync(Stream, ct));
            var pulled = 0;
            for (var page = 0; page < MaxPagesPerRun; page++)
            {
                var response = await api.PullAsync(cursor, PageSize, ct);
                var steps = response.Movements.Chunk(StepSize).ToList();
                for (var i = 0; i < steps.Count - 1; i++)
                {
                    var step = steps[i];
                    pulled += await WriteAsync(scopes, (sp, t) => sp.GetRequiredService<SharedStockApplier>().ApplyAsync(tenantId, branchId, step, [], [], t), ct);
                }

                if (response.Cursor != cursor)
                {
                    pulled += await WriteAsync(scopes, async (sp, t) =>
                    {
                        var added = await sp.GetRequiredService<SharedStockApplier>().ApplyAsync(tenantId, branchId, steps.LastOrDefault() ?? [],
                            response.ServiceCosts ?? response.Costs, response.ServiceLevels ?? response.Levels, t);
                        await sp.GetRequiredService<SharedStockApplier>().ApplyExpiriesAsync(tenantId, branchId, response.Expiries ?? [], t);
                        await sp.GetRequiredService<SharedStockApplier>().ApplyDeliveriesAsync(tenantId, branchId, response.Deliveries ?? [], t);
                        await sp.GetRequiredService<ISharedStockStore>().SetCursorAsync(Stream, response.Cursor, clock.UtcNow, t);
                        return added;
                    }, ct);
                    cursor = response.Cursor;
                }

                if (!response.HasMore)
                {
                    pulled += await RetryWaitingAsync(scopes, tenantId, branchId, ct);
                    await UpToDateAsync(scopes, clock, state, response, ct);
                    if (pulled > 0)
                    {
                        state.RaiseStockChanged();
                    }

                    return (pulled, false, null);
                }
            }

            state.RaiseStockChanged();
            return (pulled, true, null);
        }
        catch (CloudRequestException ex) when (ex.StatusCode == 404)
        {
            return (0, false, null); // a server from before shared stock
        }
        catch (CloudRequestException ex)
        {
            return (0, false, ex.Message);
        }
    }

    /// <summary>Changes that came before their product: the products are downloaded first in every full run.</summary>
    private static async Task<int> RetryWaitingAsync(IServiceScopeFactory scopes, Guid tenantId, Guid branchId, CancellationToken ct)
    {
        var waiting = await ReadAsync(scopes, s => s.WaitingAsync(PageSize, ct));
        var applied = 0;
        foreach (var step in waiting.Chunk(StepSize))
        {
            applied += await WriteAsync(scopes, async (sp, t) =>
            {
                var applier = sp.GetRequiredService<SharedStockApplier>();
                await applier.ApplyExpiriesAsync(tenantId, branchId, step.Where(w => w.Expiry is not null).Select(w => w.Expiry!).ToList(), t);
                return await applier.ApplyAsync(tenantId, branchId, step.Where(w => w.Movement is not null).Select(w => w.Movement!).ToList(), [],
                    step.Where(w => w.Level is not null).Select(w => w.Level!).ToList(), t);
            }, ct);
        }

        return applied;
    }

    private static async Task UpToDateAsync(IServiceScopeFactory scopes, IClock clock, StockSyncState state, StockPullResponse response, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var (newRules, newHeld) = await WriteAsync(scopes, async (sp, t) =>
        {
            var settings = sp.GetRequiredService<IAppSettingsRepository>();
            await settings.SetAsync(AppSettingKeys.StockUpdatedAt, now.ToString("O", CultureInfo.InvariantCulture), t);
            if (response.Rules is { } rules)
            {
                await settings.SetAsync(AppSettingKeys.StockRules, LastPieceSettingsHandler.Write(rules), t);
            }

            if (response.ExpiryDays is { } days)
            {
                await settings.SetAsync(AppSettingKeys.StockExpiryDays, days.ToString(CultureInfo.InvariantCulture), t);
            }

            return response.Orders is { } orders
                ? await sp.GetRequiredService<StoreHolds>().UpdateAsync(orders, response.Held ?? [], t)
                : (Rules: false, Held: false);
        }, ct);
        state.Confirm(now);
        await using var scope = scopes.CreateAsyncScope();
        var signal = scope.ServiceProvider.GetRequiredService<StoreOrderSignal>();
        if (newRules)
        {
            signal.RaiseSettings();
        }

        if (newHeld)
        {
            state.RaiseStockChanged(); // the tiles show what is held
        }
    }

    /// <summary>
    /// Once a day, when nothing waits in either direction: the stock here must equal the server's. If it does not, everything is
    /// downloaded again (what is here already is skipped) and the provider is told.
    /// </summary>
    /// <returns>Whether the list has to be downloaded again.</returns>
    public static async Task<bool> CheckAsync(IServiceScopeFactory scopes, ICloudStockApi api, Guid branchId, IClock clock, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var last = await sp.GetRequiredService<IAppSettingsRepository>().GetAsync(AppSettingKeys.StockCheckedAt, ct);
        if (DateTimeOffset.TryParse(last, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && clock.UtcNow - at < CheckEvery && at <= clock.UtcNow)
        {
            return false;
        }

        var store = sp.GetRequiredService<ISharedStockStore>();
        var outbox = sp.GetRequiredService<IOutboxSender>();
        StockTotalsResponse server;
        try
        {
            server = await api.TotalsAsync(ct);
        }
        catch (CloudRequestException)
        {
            return false;
        }

        if (server.ServiceTotals is null)
        {
            return false; // a server from before services: it can't be compared
        }

        var differs = false;
        var compared = false;
        await sp.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(async t =>
        {
            // Read inside the transaction: nothing is sold or uploaded in between.
            if (await outbox.SummaryAsync(t) is not { Pending: 0, Rejected: 0 } || await store.CountWaitingAsync(t) > 0
                || await store.CursorAsync(Stream, t) != server.Cursor)
            {
                return;
            }

            compared = true;
            await sp.GetRequiredService<SharedStockApplier>().RebuildAsync(branchId, t);
            var here = await store.LedgerTotalsAsync(branchId, t);
            var there = server.ServiceTotals.Where(x => x.MovementCount > 0 && Enum.TryParse<BusinessArea>(x.Area, out _))
                .ToDictionary(x => (x.ProductId, Enum.Parse<BusinessArea>(x.Area!)));
            differs = here.Count != there.Count || here.Any(h => !there.TryGetValue(h.Key, out var s) || s.OnHand != h.Value.OnHand || s.MovementCount != h.Value.MovementCount);
            if (differs)
            {
                await store.SetCursorAsync(Stream, 0, clock.UtcNow, t);
            }
            else
            {
                var stock = sp.GetRequiredService<IStockRepository>();
                foreach (var b in (await stock.ListBalancesAsync(branchId, null, t)).Where(b => there.TryGetValue((b.ProductId, b.Area), out var s) && s.AverageCost != b.AverageCost.Amount))
                {
                    (await stock.GetBalanceAsync(branchId, b.ProductId, b.Area, t))?.AdoptCost(new Domain.Common.Money(there[(b.ProductId, b.Area)].AverageCost), clock.UtcNow);
                }
            }

            await sp.GetRequiredService<IAppSettingsRepository>().SetAsync(AppSettingKeys.StockCheckedAt, clock.UtcNow.ToString("O", CultureInfo.InvariantCulture), t);
        }, ct);
        if (compared && differs)
        {
            sp.GetService<IAppProblemLog>()?.Add(new StockTotalsDifferException());
        }

        return differs;
    }

    private static async Task<T> ReadAsync<T>(IServiceScopeFactory scopes, Func<ISharedStockStore, Task<T>> read)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<ISharedStockStore>());
    }

    private static async Task<T> WriteAsync<T>(IServiceScopeFactory scopes, Func<IServiceProvider, CancellationToken, Task<T>> write, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        T result = default!;
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(async t => result = await write(scope.ServiceProvider, t), ct);
        return result;
    }
}
