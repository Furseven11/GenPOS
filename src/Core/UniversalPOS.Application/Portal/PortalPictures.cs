using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Application.Portal;

/// <summary>The picture of one product, for its page.</summary>
/// <param name="Hash">Null: none was chosen on the portal. A counter may still have its own.</param>
/// <param name="Counters">How many counters are in use.</param>
/// <param name="Missing">The names of those that don't have it yet.</param>
public sealed record PortalPicture(string? Hash, long RowVersion, int Counters, IReadOnlyList<string> Missing);

/// <summary>
/// Product pictures chosen on the owner's portal (docs/SPRINT-42.md). They go to every counter. The server hands them on and keeps none:
/// its database only knows which picture a product has and who has it. To show one later the portal asks a counter that is online.
/// </summary>
public sealed class PortalPictureHandler(IPortalCatalogStore store, ICloudPictureStore pictures, IPictureShelf shelf, IPortalQueries queries, IPortalAuditLog audit,
    IClock clock, IAccountStore accounts)
{
    /// <summary>The first app that takes pictures.</summary>
    public static readonly Version FirstApp = new(0, 45, 0);

    /// <summary>At most this many wait on the server for one business: 2,000 are about 60 MB.</summary>
    public const int MaxWaiting = 2000;

    /// <summary>How long the page waits for a counter to send the picture.</summary>
    public static readonly TimeSpan CounterTime = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<PortalPicture> GetAsync(PortalActor actor, Guid productId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var record = await store.MasterAsync(actor.TenantId, ProductPictures.Kind, productId, cancellationToken);
        var hash = (await pictures.CurrentAsync(actor.TenantId, [productId], cancellationToken)).GetValueOrDefault(productId);
        if (hash is null)
        {
            return new PortalPicture(null, record?.RowVersion ?? 0, 0, []);
        }

        var key = new PictureKey(productId, hash);
        var have = (await pictures.HoldersAsync(actor.TenantId, [key], cancellationToken))[key].ToHashSet();
        var counters = (await queries.DevicesAsync(actor.TenantId, cancellationToken)).Where(d => !d.IsBlocked).ToList();
        return new PortalPicture(hash, record?.RowVersion ?? 0, counters.Count, counters.Where(d => !have.Contains(d.Id))
            .Select(d => Version.TryParse(d.AppVersion, out var app) && app >= FirstApp ? d.Name : $"{d.Name} (needs app {FirstApp})").ToList());
    }

    /// <param name="content">A small JPEG; js/picture.js makes it from whatever the owner chose.</param>
    /// <param name="version">The version the page showed.</param>
    public async Task SaveAsync(PortalActor actor, Guid productId, long version, byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        if (!ProductPictures.IsJpeg(content))
        {
            throw new PortalCatalogException("This picture can't be used. Choose a photo (JPG or PNG).");
        }

        var name = await NameAsync(actor, productId, cancellationToken);
        if (shelf.Count(actor.TenantId) >= MaxWaiting)
        {
            throw new PortalCatalogException("Too many pictures still wait for your counters. Turn the counters on, let them sync, then add more.");
        }

        var key = new PictureKey(productId, ProductPictures.HashOf(content));
        await shelf.PutAsync(actor.TenantId, key, content, cancellationToken); // before the counters hear about it
        await WriteAsync(actor, productId, version, key.Hash, cancellationToken);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "product.picture_set", name, cancellationToken);
    }

    /// <summary>From every counter. A picture somebody took on a counter itself stays there.</summary>
    public async Task RemoveAsync(PortalActor actor, Guid productId, long version, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await PortalPlan.EnsureCentralAsync(accounts, actor, cancellationToken);
        var name = await NameAsync(actor, productId, cancellationToken);
        await WriteAsync(actor, productId, version, null, cancellationToken);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "product.picture_removed", name, cancellationToken);
    }

    /// <summary>The picture itself: from here while it waits for a counter, else from a counter that is online. Null when none answers in time.</summary>
    public async Task<byte[]?> ReadAsync(PortalActor actor, Guid productId, string hash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!ProductPictures.IsHash(hash))
        {
            return null;
        }

        var key = new PictureKey(productId, hash);
        if (await shelf.ReadAsync(actor.TenantId, key, cancellationToken) is { } here)
        {
            return here;
        }

        if ((await pictures.CurrentAsync(actor.TenantId, [productId], cancellationToken)).GetValueOrDefault(productId) != hash
            || !(await pictures.HoldersAsync(actor.TenantId, [key], cancellationToken))[key].Any())
        {
            return null;
        }

        if (shelf.Want(actor.TenantId, key))
        {
            await pictures.WakeAsync(actor.TenantId, cancellationToken);
        }

        var until = clock.UtcNow + CounterTime;
        while (clock.UtcNow < until)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
            if (await shelf.ReadAsync(actor.TenantId, key, cancellationToken) is { } came)
            {
                return came;
            }
        }

        return null;
    }

    private async Task<string> NameAsync(PortalActor actor, Guid productId, CancellationToken ct)
    {
        var product = await store.ProductAsync(actor.TenantId, productId, ct) ?? throw new PortalNotFoundException("This product is not in your business.");
        using var doc = JsonDocument.Parse(product.PayloadJson);
        return doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : productId.ToString();
    }

    private async Task WriteAsync(PortalActor actor, Guid productId, long version, string? hash, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var payload = JsonSerializer.Serialize(new { id = productId, tenantId = actor.TenantId, hash, rowVersion = version + 1, updatedAt = now }, Json);
        if (version < 0 || !await store.SaveAsync(actor.TenantId, actor.UserId,
            [new PortalMasterWrite(ProductPictures.Kind, productId, productId, version, version + 1, payload)], now, ct))
        {
            throw new PortalCatalogException("The picture was changed on another page meanwhile. Open the product again.");
        }
    }
}
