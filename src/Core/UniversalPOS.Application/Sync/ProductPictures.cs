using System.Security.Cryptography;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Sync;

/// <summary>What the portal, the server and the devices agree on about a product's picture (docs/SPRINT-41.md).</summary>
public static class ProductPictures
{
    /// <summary>The kind of the master record: which picture a product has, never the picture itself. Its id is the product's.</summary>
    public const string Kind = "product_picture";

    /// <summary>The portal makes them smaller in the browser first; a usual one is 20 to 40 KB.</summary>
    public const int MaxBytes = 120 * 1024;

    public static string HashOf(byte[] picture) => Convert.ToHexStringLower(SHA256.HashData(picture));

    /// <summary>Checked before a hash becomes part of a file name.</summary>
    public static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower);

    public static bool IsJpeg(byte[]? picture) => picture is { Length: > 100 and <= MaxBytes } && picture[0] == 0xFF && picture[1] == 0xD8 && picture[2] == 0xFF;

    /// <summary>Its file name on a device. It says which picture it is, so nothing else has to remember that.</summary>
    public static string FileOf(PictureKey picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        return $"{picture.ProductId:N}-{picture.Hash[..32]}.jpg";
    }

    /// <summary>Whether a product's picture on a device came from the portal; one taken on the device itself has another name.</summary>
    public static bool IsFromPortal(Guid productId, string? file) => file?.StartsWith($"{productId:N}-", StringComparison.Ordinal) == true;
}

/// <summary>
/// The server's short-stay place for pictures: files outside the database, in no backup. A picture stays until the counters have it;
/// a counter that comes later gets it from one that has it, through here (docs/SPRINT-41.md).
/// </summary>
public interface IPictureShelf
{
    Task<byte[]?> ReadAsync(Guid tenantId, PictureKey picture, CancellationToken cancellationToken = default);

    bool Has(Guid tenantId, PictureKey picture);

    /// <summary>Puts it there and forgets that it was wanted.</summary>
    Task PutAsync(Guid tenantId, PictureKey picture, byte[] content, CancellationToken cancellationToken = default);

    /// <summary>How many pictures of this business are there now.</summary>
    int Count(Guid tenantId);

    /// <summary>Notes that somebody waits for it.</summary>
    /// <returns>True when it is time to wake the counters: not asked for in the last minutes.</returns>
    bool Want(Guid tenantId, PictureKey picture);

    /// <summary>What is waited for and not there.</summary>
    IReadOnlyList<PictureKey> Wanted(Guid tenantId);

    /// <summary>The businesses with something on the shelf.</summary>
    IReadOnlyList<Guid> Tenants();

    IReadOnlyList<(PictureKey Picture, DateTimeOffset Since)> List(Guid tenantId);

    void Remove(Guid tenantId, PictureKey picture);

    /// <summary>Forgets old questions and half-written files.</summary>
    void Tidy(Guid tenantId);
}

/// <summary>Which picture each product has, and which counters have it. In the database, without the pictures. Always for one business.</summary>
public interface ICloudPictureStore
{
    Task<IReadOnlyList<(long Seq, PictureChange Change)>> AfterAsync(Guid tenantId, long after, int max, CancellationToken cancellationToken = default);

    /// <summary>The picture each of these products has now. One without a picture is left out.</summary>
    Task<IReadOnlyDictionary<Guid, string>> CurrentAsync(Guid tenantId, IReadOnlyCollection<Guid> products, CancellationToken cancellationToken = default);

    /// <summary>The counters that have one of these pictures.</summary>
    Task<ILookup<PictureKey, Guid>> HoldersAsync(Guid tenantId, IReadOnlyCollection<PictureKey> pictures, CancellationToken cancellationToken = default);

    Task AddHolderAsync(Guid tenantId, Guid deviceId, IReadOnlyCollection<PictureKey> pictures, DateTimeOffset at, CancellationToken cancellationToken = default);

    /// <summary>The counters in use.</summary>
    Task<IReadOnlyList<Guid>> DevicesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>From the portal: tells the API to wake this business's waiting counters.</summary>
    Task WakeAsync(Guid tenantId, CancellationToken cancellationToken = default);
}

/// <summary>Server side: answers a counter about pictures. Tenant and device come from its token.</summary>
public sealed class PictureSyncHandler(ICloudPictureStore store, IPictureShelf shelf, Abstractions.IClock clock)
{
    /// <summary>At most this many are asked from one counter at a time.</summary>
    public const int MaxWanted = 20;

    /// <summary>Stays at least this long, so the owner sees it on the portal after saving.</summary>
    public static readonly TimeSpan ShortStay = TimeSpan.FromHours(1);

    /// <summary>A counter that is off for longer gets it from another counter instead.</summary>
    public static readonly TimeSpan LongStay = TimeSpan.FromDays(7);

    /// <returns>Wake = the waiting counters have something to do.</returns>
    public async Task<(PictureSyncResponse Answer, bool Wake)> HandleAsync(Guid tenantId, Guid deviceId, PictureSyncRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var have = Clean(request.Have);
        var need = Clean(request.Need);
        var current = await store.CurrentAsync(tenantId, have.Concat(need).Select(k => k.ProductId).Distinct().ToList(), cancellationToken);
        bool IsCurrent(PictureKey k) => current.GetValueOrDefault(k.ProductId) == k.Hash;
        await store.AddHolderAsync(tenantId, deviceId, have.Where(IsCurrent).ToList(), clock.UtcNow, cancellationToken);

        var wake = request.Sent > 0;
        var ready = new List<PictureKey>();
        foreach (var k in need.Where(IsCurrent))
        {
            if (shelf.Has(tenantId, k))
            {
                ready.Add(k);
            }
            else
            {
                wake |= shelf.Want(tenantId, k);
            }
        }

        IReadOnlyList<PictureKey> wanted = shelf.Wanted(tenantId);
        if (wanted.Count > 0)
        {
            var holders = await store.HoldersAsync(tenantId, wanted, cancellationToken);
            wanted = wanted.Where(k => holders[k].Contains(deviceId)).Take(MaxWanted).ToList();
        }

        var rows = await store.AfterAsync(tenantId, Math.Max(0, request.After), PictureSyncRequest.MaxKeys + 1, cancellationToken);
        var page = rows.Take(PictureSyncRequest.MaxKeys).ToList();
        return (new PictureSyncResponse(page.Count == 0 ? Math.Max(0, request.After) : page[^1].Seq, rows.Count > page.Count, page.ConvertAll(r => r.Change), ready,
            need.Where(k => !IsCurrent(k)).ToList(), wanted), wake);
    }

    public Task<byte[]?> ReadAsync(Guid tenantId, PictureKey picture, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(picture);
        return ProductPictures.IsHash(picture.Hash) ? shelf.ReadAsync(tenantId, picture, cancellationToken) : Task.FromResult<byte[]?>(null);
    }

    /// <summary>A counter gives back a picture for the others. Only one that somebody waits for, and only exactly the one the owner chose.</summary>
    public async Task<bool> GiveAsync(Guid tenantId, PictureKey picture, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(picture);
        if (!ProductPictures.IsHash(picture.Hash) || !ProductPictures.IsJpeg(content) || ProductPictures.HashOf(content) != picture.Hash
            || !shelf.Wanted(tenantId).Contains(picture))
        {
            return false;
        }

        await shelf.PutAsync(tenantId, picture, content, cancellationToken);
        return true;
    }

    /// <summary>Takes away what no longer has to be here, for one business.</summary>
    public async Task ClearAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        shelf.Tidy(tenantId);
        var here = shelf.List(tenantId);
        if (here.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        var current = await store.CurrentAsync(tenantId, here.Select(h => h.Picture.ProductId).Distinct().ToList(), cancellationToken);
        var holders = await store.HoldersAsync(tenantId, here.Select(h => h.Picture).ToList(), cancellationToken);
        var devices = await store.DevicesAsync(tenantId, cancellationToken);
        foreach (var (picture, since) in here)
        {
            var have = holders[picture].Intersect(devices).Count();
            // The last copy is never thrown away: it stays until at least one counter has it.
            if (now - since > ShortStay && (current.GetValueOrDefault(picture.ProductId) != picture.Hash
                || (have > 0 && (have == devices.Count || now - since > LongStay))))
            {
                shelf.Remove(tenantId, picture);
            }
        }
    }

    private static List<PictureKey> Clean(IReadOnlyList<PictureKey>? keys) =>
        (keys ?? []).Where(k => k is not null && ProductPictures.IsHash(k.Hash)).Distinct().Take(PictureSyncRequest.MaxKeys).ToList();
}
