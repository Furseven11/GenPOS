using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>A downloaded record that could not be applied yet, kept to try again.</summary>
public sealed record PullProblem(SyncChangeDto Change, string Reason, DateTimeOffset At);

/// <summary>
/// Device side of the download (Sprint 10 Step 3), run after a clean upload. Pages through the server's master-data changes
/// from the saved cursor and applies them with <see cref="MasterDataApplier"/>. A page is applied in one transaction with the
/// new cursor; if anything in it fails, the page is applied again one record at a time so one bad record can't hold the
/// rest back. Records that have to wait (a missing unit, a SKU or barcode already used here) are kept and tried again at
/// the end of every download.
/// </summary>
internal static class SyncPullRunner
{
    public const int PageSize = 500;
    public const int MaxPagesPerRun = 20;
    public const int MaxProblems = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Task<(int Pulled, string? Error)> RunAsync(IServiceScopeFactory scopes, ICloudSyncApi api, Guid tenantId, DateTimeOffset now,
        CancellationToken ct) => RunAsync(scopes, api.PullAsync, AppSettingKeys.SyncPullCursor, tenantId, now, ct);

    /// <summary>
    /// Stock transfers of this store (Sprint 13), after the master data so the products are here first. A server from before
    /// transfers answers 404: there is nothing to download from it.
    /// </summary>
    public static async Task<(int Pulled, string? Error)> RunTransfersAsync(IServiceScopeFactory scopes, ICloudTransferApi api, Guid tenantId,
        DateTimeOffset now, CancellationToken ct) => await RunAsync(scopes, async (after, max, t) =>
    {
        try
        {
            return await api.PullAsync(after, max, t);
        }
        catch (Devices.CloudRequestException ex) when (ex.StatusCode == 404)
        {
            return new PullResponse(string.Empty, after, false, []);
        }
    }, AppSettingKeys.SyncTransferCursor, tenantId, now, ct);

    /// <summary>
    /// What the other devices of this store did in Computers and gadgets (Sprint 14). A server from before it answers 404: there is
    /// nothing to download from it.
    /// </summary>
    public static async Task<(int Pulled, string? Error)> RunStoreAsync(IServiceScopeFactory scopes, ICloudGadgetApi api, Guid tenantId,
        DateTimeOffset now, CancellationToken ct) => await RunAsync(scopes, async (after, max, t) =>
    {
        try
        {
            return await api.PullAsync(after, max, t);
        }
        catch (Devices.CloudRequestException ex) when (ex.StatusCode == 404)
        {
            return new PullResponse(string.Empty, after, false, []);
        }
    }, AppSettingKeys.SyncStoreCursor, tenantId, now, ct);

    private static async Task<(int Pulled, string? Error)> RunAsync(IServiceScopeFactory scopes, Func<long, int, CancellationToken, Task<PullResponse>> pull,
        string cursorKey, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var cursor = long.TryParse(await ReadAsync(scopes, cursorKey, ct), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c)
            ? c : 0;
        var problems = await ProblemsAsync(scopes, ct);

        var pulled = 0;
        for (var page = 0; page < MaxPagesPerRun; page++)
        {
            PullResponse response;
            try
            {
                response = await pull(cursor, PageSize, ct);
            }
            catch (Devices.CloudRequestException ex)
            {
                return (pulled, ex.Message);
            }

            if (response.Changes.Count == 0)
            {
                break;
            }

            var waiting = await ApplyPageAsync(scopes, tenantId, response.Changes, ct);
            foreach (var (change, reason) in waiting)
            {
                problems.RemoveAll(p => p.Change.Kind == change.Kind && p.Change.Id == change.Id);
                problems.Add(new PullProblem(change, reason, now));
            }

            // Only the newest version of a record matters; drop older waiting copies once a newer one is applied.
            var applied = response.Changes.Where(x => waiting.All(w => w.Change.Id != x.Id || w.Change.Kind != x.Kind)).ToList();
            problems.RemoveAll(p => applied.Any(a => a.Kind == p.Change.Kind && a.Id == p.Change.Id && a.RowVersion >= p.Change.RowVersion));
            if (problems.Count > MaxProblems)
            {
                problems = problems.Skip(problems.Count - MaxProblems).ToList();
            }

            cursor = response.Cursor;
            await SaveAsync(scopes, cursorKey, cursor, problems, ct);
            pulled += response.Changes.Count;
            if (!response.HasMore)
            {
                break;
            }
        }

        // Then the records that were waiting: what they waited for may have arrived now.
        if (problems.Count > 0)
        {
            var still = new List<PullProblem>();
            foreach (var problem in problems)
            {
                if (await ApplyOneAsync(scopes, tenantId, problem.Change, ct) is { } reason)
                {
                    still.Add(problem with { Reason = reason });
                }
            }

            problems = still;
            await SaveAsync(scopes, cursorKey, cursor, problems, ct);
        }

        return (pulled, null);
    }

    private static async Task<List<(SyncChangeDto Change, string Reason)>> ApplyPageAsync(IServiceScopeFactory scopes, Guid tenantId,
        IReadOnlyList<SyncChangeDto> changes, CancellationToken ct)
    {
        // In small steps that let sales go first (docs/SPRINT-20.md). The cursor is saved after the whole page; applying again changes nothing.
        var ordered = changes.OrderBy(x => Rank(x)).ThenBy(x => x.Sequence).ToList();
        var result = new List<(SyncChangeDto, string)>();
        foreach (var step in ordered.Chunk(SharedStockRunner.StepSize))
        {
            result.AddRange(await ApplyStepAsync(scopes, tenantId, step, ct));
        }

        return result;
    }

    /// <summary>The whole step in one transaction; on any failure, one record per transaction.</summary>
    private static async Task<List<(SyncChangeDto Change, string Reason)>> ApplyStepAsync(IServiceScopeFactory scopes, Guid tenantId,
        IReadOnlyList<SyncChangeDto> ordered, CancellationToken ct)
    {
        var waiting = new List<(SyncChangeDto, string)>();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var applier = scope.ServiceProvider.GetRequiredService<MasterDataApplier>();
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(async t =>
            {
                foreach (var change in ordered)
                {
                    // A returned reason changed nothing; a broken rule throws and the page is redone record by record.
                    if (await applier.ApplyAsync(tenantId, change, t) is { } reason)
                    {
                        waiting.Add((change, reason));
                    }
                }
            }, ct);
            return waiting;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            waiting.Clear();
            foreach (var change in ordered)
            {
                if (await ApplyOneAsync(scopes, tenantId, change, ct) is { } reason)
                {
                    waiting.Add((change, reason));
                }
            }

            return waiting;
        }
    }

    private static async Task<string?> ApplyOneAsync(IServiceScopeFactory scopes, Guid tenantId, SyncChangeDto change, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var applier = scope.ServiceProvider.GetRequiredService<MasterDataApplier>();
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(async t =>
            {
                if (await applier.ApplyAsync(tenantId, change, t) is { } reason)
                {
                    throw new PageFailedException(reason); // roll back anything half-done
                }
            }, ct);
            return null;
        }
        catch (PageFailedException ex)
        {
            return ex.Message;
        }
        catch (UniversalPOS.Domain.Common.DomainException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "Could not be saved on this device: " + ex.GetBaseException().Message;
        }
    }

    private static int Rank(SyncChangeDto change) => change.Kind switch
    {
        // Deleted by the owner: after the products that no longer have it.
        "category" or "brand" when MasterDataApplier.IsDeleted(change.Payload) => 7,
        "unit" => 0,
        "category" => 1,
        "brand" => 2,
        "price_list" => 3,
        "product" => 4,
        "price" => 5,
        _ => 6,
    };

    private static async Task<string?> ReadAsync(IServiceScopeFactory scopes, string key, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAppSettingsRepository>().GetAsync(key, ct);
    }

    public static async Task<List<PullProblem>> ProblemsAsync(IServiceScopeFactory scopes, CancellationToken ct) =>
        Parse(await ReadAsync(scopes, AppSettingKeys.SyncPullProblems, ct));

    public static async Task<List<PullProblem>> ProblemsAsync(IAppSettingsRepository settings, CancellationToken ct) =>
        Parse(await settings.GetAsync(AppSettingKeys.SyncPullProblems, ct));

    private static List<PullProblem> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<PullProblem>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static async Task SaveAsync(IServiceScopeFactory scopes, string cursorKey, long cursor, List<PullProblem> problems, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsRepository>();
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(async t =>
        {
            await settings.SetAsync(cursorKey, cursor.ToString(CultureInfo.InvariantCulture), t);
            await settings.SetAsync(AppSettingKeys.SyncPullProblems, problems.Count == 0 ? string.Empty : JsonSerializer.Serialize(problems, Json), t);
        }, ct);
    }

    private sealed class PageFailedException(string message) : Exception(message);
}
