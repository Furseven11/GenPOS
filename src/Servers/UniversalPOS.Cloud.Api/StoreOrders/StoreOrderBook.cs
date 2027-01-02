using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.StoreOrders;

namespace UniversalPOS.Cloud.Api.StoreOrders;

/// <summary>A working poster with the branches its customers can choose.</summary>
public sealed record OpenPoster(string Code, StoreOrderPoster Poster, StoreOrderStore Store)
{
    /// <summary>The poster's own branch, then the others that the owner lists.</summary>
    public IEnumerable<StoreOrderBranch> Branches => Store.Branches.Where(b => b.Id == Poster.BranchId).Concat(Store.Branches.Where(b => b.Id != Poster.BranchId && b.Settings.Listed));

    /// <summary>A branch in the page's words: means nothing anywhere else, and no id of ours leaves the server.</summary>
    public string KeyOf(StoreOrderBranch branch) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes($"{Code}:{branch.Id:N}")))[..12];

    public StoreOrderBranch? Branch(string key) => Branches.FirstOrDefault(b => KeyOf(b) == key);
}

/// <summary>Looks posters up, and remembers them for some seconds so that customers looking around don't ask the database for every picture.</summary>
public sealed class StoreOrderBook(OrderingOptions options) : IDisposable
{
    private readonly MemoryCache _copies = new(new MemoryCacheOptions { SizeLimit = 5_000 });

    /// <summary>Null for a code we don't know or that was turned off. The request is then inside the poster's business for the database.</summary>
    /// <param name="fresh">Asks the database in any case: for an order.</param>
    public async Task<OpenPoster?> FindAsync(string code, ICloudStoreOrders orders, ITenantScope tenants, bool fresh, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(tenants);
        if (!OrderLinkCode.IsOne(code))
        {
            return null;
        }

        if (fresh || !_copies.TryGetValue(code, out OpenPoster? found))
        {
            found = null;
            if (await orders.FindPosterAsync(code, ct) is { Enabled: true } poster)
            {
                tenants.Enter(poster.TenantId);
                return Keep(code, new OpenPoster(code, poster, await orders.StoreAsync(poster.TenantId, ct)));
            }

            return Keep(code, found);
        }

        if (found is not null)
        {
            tenants.Enter(found.Poster.TenantId);
        }

        return found;
    }

    private OpenPoster? Keep(string code, OpenPoster? poster)
    {
        if (options.CopySeconds > 0)
        {
            _copies.Set(code, poster, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(options.CopySeconds), Size = 1 });
        }

        return poster;
    }

    public void Dispose() => _copies.Dispose();
}
