using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Sync;

/// <summary>Device side of the pictures (docs/SPRINT-42.md). Failures throw <see cref="CloudRequestException"/>; 404 on the question is a server from before.</summary>
public interface ICloudPictureApi
{
    /// <param name="body">The exact JSON bytes of the <see cref="PictureSyncRequest"/> (the signature covers them).</param>
    Task<PictureSyncResponse> AskAsync(byte[] body, string signatureBase64, CancellationToken cancellationToken = default);

    /// <summary>Null when it is no longer on the server.</summary>
    Task<byte[]?> GetAsync(PictureKey picture, CancellationToken cancellationToken = default);

    Task GiveAsync(PictureKey picture, byte[] content, string signatureBase64, CancellationToken cancellationToken = default);
}

/// <summary>The product pictures in the app's data folder, by file name.</summary>
public interface IProductPictureFiles
{
    bool Exists(string file);

    Task<byte[]?> ReadAsync(string file, CancellationToken cancellationToken = default);

    Task WriteAsync(string file, byte[] content, CancellationToken cancellationToken = default);

    void Delete(string file);
}

/// <summary>
/// Brings the pictures the owner chose on the portal to this device, and lends them to the other counters when the server no longer has
/// them. Runs by itself beside the sync, never inside it: sales don't wait for pictures. One run at a time.
/// </summary>
public sealed class PictureSync(IServiceScopeFactory scopes, IDeviceKeyStore keys, IDeviceCredentialVault vault, ILogger<PictureSync> logger) : IAsyncDisposable, IDisposable
{
    /// <summary>Saved after this many pictures, so a stopped app goes on where it was.</summary>
    private const int Step = 25;

    /// <summary>Far above what one run needs; it only ends a loop that should not be there.</summary>
    private const int MaxRounds = 1000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private Task _run = Task.CompletedTask;
    private bool _again;
    private bool _disposed;

    /// <param name="Waiting">Known, but the picture is not here yet.</param>
    /// <param name="Report">Here, but the server doesn't know that yet.</param>
    private sealed record State(Guid DeviceId, long Cursor, List<PictureKey> Waiting, List<PictureKey> Report);

    /// <summary>Starts a run in the background, or one more after the run that is going.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _again = true;
            if (_run.IsCompleted)
            {
                _run = Task.Run(LoopAsync);
            }
        }
    }

    private async Task LoopAsync()
    {
        while (true)
        {
            lock (_lock)
            {
                if (!_again || _disposed)
                {
                    _run = Task.CompletedTask; // inside the lock, so a start from now on makes a new run
                    return;
                }

                _again = false;
            }

            try
            {
                await RunAsync(_stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning(ex, "Product pictures could not be brought up to date; the next sync tries again");
            }
        }
    }

    /// <summary>Until nothing is left to fetch, report or lend. What can't be had now waits for the next run.</summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (await vault.GetAsync(cancellationToken) is not { } credential)
            {
                return;
            }

            await using var scope = scopes.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<ICloudPictureApi>() is not { } api || scope.ServiceProvider.GetService<IProductPictureFiles>() is not { } files
                || await scope.ServiceProvider.GetRequiredService<DeviceAccessState>().GetRevokedAtAsync(cancellationToken) is not null)
            {
                return;
            }

            try
            {
                await ExchangeAsync(api, files, credential.DeviceId, cancellationToken);
            }
            catch (CloudRequestException)
            {
                // Offline, or a server from before pictures: with a later sync.
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ExchangeAsync(ICloudPictureApi api, IProductPictureFiles files, Guid deviceId, CancellationToken ct)
    {
        var state = await LoadAsync(deviceId, ct);
        await TakeAsync(state, state.Waiting.Where(k => files.Exists(ProductPictures.FileOf(k))).ToList(), files, ct); // the product may have come meanwhile
        var given = 0;
        for (var round = 0; round < MaxRounds; round++)
        {
            var report = state.Report.Take(PictureSyncRequest.MaxKeys).ToList();
            var need = state.Waiting.Where(k => !files.Exists(ProductPictures.FileOf(k))).Take(PictureSyncRequest.MaxKeys).ToList();
            var body = JsonSerializer.SerializeToUtf8Bytes(new PictureSyncRequest(state.Cursor, report, need, given), Json);
            var answer = await api.AskAsync(body, await SignAsync(body, ct), ct);
            given = 0;

            state.Report.RemoveAll(report.Contains);
            state.Waiting.RemoveAll(answer.Gone.Contains);
            var after = state with { Cursor = answer.Cursor };
            await ApplyAsync(after, answer.Changes, files, ct);
            state = after;

            foreach (var k in answer.Wanted.Where(k => ProductPictures.IsHash(k.Hash)))
            {
                if (await files.ReadAsync(ProductPictures.FileOf(k), ct) is { } content)
                {
                    given += await GiveAsync(api, k, content, ct) ? 1 : 0;
                }
            }

            var fetched = 0;
            foreach (var step in answer.Ready.Where(state.Waiting.Contains).ToList().Chunk(Step))
            {
                var got = new List<PictureKey>();
                foreach (var k in step)
                {
                    if (await api.GetAsync(k, ct) is { } content && ProductPictures.IsJpeg(content) && ProductPictures.HashOf(content) == k.Hash)
                    {
                        await files.WriteAsync(ProductPictures.FileOf(k), content, ct);
                        got.Add(k);
                    }
                }

                await TakeAsync(state, got, files, ct);
                fetched += got.Count;
            }

            // Those that are not on the server go to the end, so the next question is about others.
            var asked = need.Where(state.Waiting.Contains).ToList();
            var others = state.Waiting.Count > need.Count;
            state.Waiting.RemoveAll(asked.Contains);
            state.Waiting.AddRange(asked);
            if (!answer.HasMore && answer.Changes.Count == 0 && fetched == 0 && given == 0 && state.Report.Count == 0 && !(others && round < state.Waiting.Count / PictureSyncRequest.MaxKeys))
            {
                await SaveAsync(state, ct);
                return;
            }
        }
    }

    private async Task<bool> GiveAsync(ICloudPictureApi api, PictureKey picture, byte[] content, CancellationToken ct)
    {
        try
        {
            await api.GiveAsync(picture, content, await SignAsync(content, ct), ct);
            return true;
        }
        catch (CloudRequestException ex) when (ex.StatusCode is 400 or 409)
        {
            return false; // no longer wanted, or this copy is damaged
        }
    }

    private async Task<string> SignAsync(byte[] body, CancellationToken ct) => Convert.ToBase64String(await keys.SignAsync(DeviceSigning.PushPayload(body), ct));

    /// <summary>Notes what the owner changed; the new place in the list is saved with it.</summary>
    private async Task ApplyAsync(State state, IReadOnlyList<PictureChange> changes, IProductPictureFiles files, CancellationToken ct)
    {
        var removed = new List<Guid>();
        foreach (var change in changes)
        {
            state.Waiting.RemoveAll(k => k.ProductId == change.ProductId);
            state.Report.RemoveAll(k => k.ProductId == change.ProductId);
            removed.Remove(change.ProductId);
            if (change.Hash is null)
            {
                removed.Add(change.ProductId);
            }
            else if (ProductPictures.IsHash(change.Hash))
            {
                state.Waiting.Add(new PictureKey(change.ProductId, change.Hash));
            }
        }

        var old = new List<string>();
        await SaveAsync(state, ct, async (products, c) =>
        {
            old.Clear();
            foreach (var product in await FindAsync(products, removed, c))
            {
                // A picture somebody took on this device stays.
                if (ProductPictures.IsFromPortal(product.Id, product.ImageFile))
                {
                    old.Add(product.ImageFile!);
                    product.ShowPicture(null);
                }
            }
        });
        old.ForEach(files.Delete);
        await TakeAsync(state, state.Waiting.Where(k => files.Exists(ProductPictures.FileOf(k))).ToList(), files, ct);
    }

    /// <summary>Shows pictures that are here now. One whose product has not come yet goes on waiting.</summary>
    private async Task TakeAsync(State state, IReadOnlyList<PictureKey> pictures, IProductPictureFiles files, CancellationToken ct)
    {
        foreach (var step in pictures.Chunk(Step))
        {
            var old = new List<string>();
            var shown = new List<PictureKey>();
            var next = new State(state.DeviceId, state.Cursor, [.. state.Waiting], [.. state.Report]);
            await SaveAsync(next, ct, async (products, c) =>
            {
                old.Clear();
                shown.Clear();
                var here = (await FindAsync(products, step.Select(k => k.ProductId), c)).ToDictionary(p => p.Id);
                foreach (var k in step)
                {
                    if (!here.TryGetValue(k.ProductId, out var product))
                    {
                        continue;
                    }

                    var file = ProductPictures.FileOf(k);
                    if (product.ImageFile != file)
                    {
                        if (ProductPictures.IsFromPortal(product.Id, product.ImageFile))
                        {
                            old.Add(product.ImageFile!);
                        }

                        product.ShowPicture(file);
                    }

                    shown.Add(k);
                }

                next.Waiting.RemoveAll(shown.Contains);
                next.Report.RemoveAll(shown.Contains);
                next.Report.AddRange(shown);
            });
            state.Waiting.RemoveAll(shown.Contains);
            state.Report.RemoveAll(shown.Contains);
            state.Report.AddRange(shown);
            old.ForEach(files.Delete);
        }
    }

    /// <summary>One by one, because the lists of the repository are for reading only.</summary>
    private static async Task<List<Product>> FindAsync(IProductRepository products, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var found = new List<Product>();
        foreach (var id in ids.Distinct())
        {
            if (await products.GetAsync(id, ct) is { } product)
            {
                found.Add(product);
            }
        }

        return found;
    }

    private async Task<State> LoadAsync(Guid deviceId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var json = await scope.ServiceProvider.GetRequiredService<IAppSettingsRepository>().GetAsync(AppSettingKeys.SyncPictures, ct);
        try
        {
            // A backup restored on another device: that one starts from the beginning, so the server learns what it has.
            if (!string.IsNullOrEmpty(json) && JsonSerializer.Deserialize<State>(json, Json) is { Waiting: not null, Report: not null } state && state.DeviceId == deviceId)
            {
                return state;
            }
        }
        catch (JsonException)
        {
            // Start again: pictures that are here already are not fetched twice.
        }

        return new State(deviceId, 0, [], []);
    }

    private async Task SaveAsync(State state, CancellationToken ct, Func<IProductRepository, CancellationToken, Task>? change = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(async c =>
        {
            if (change is not null)
            {
                await change(sp.GetRequiredService<IProductRepository>(), c);
            }

            await sp.GetRequiredService<IAppSettingsRepository>().SetAsync(AppSettingKeys.SyncPictures, JsonSerializer.Serialize(state, Json), c);
        }, ct);
    }

    /// <summary>When the app closes without waiting: the run stops by itself, and what it had not saved comes again.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _stop.Cancel();
        if (_run.IsCompleted)
        {
            _stop.Dispose();
            _gate.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task run;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            run = _run;
        }

        await _stop.CancelAsync();
        await run;
        _stop.Dispose();
        _gate.Dispose();
    }
}
