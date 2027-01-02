using System.Security.Cryptography;
using System.Text;
using UniversalPOS.Contracts.StoreOrders;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.StoreOrders;

/// <summary>The secret part of a poster's or an order's link (docs/SPRINT-48.md): 22 characters, about 128 random bits, easy to tell apart when typed.</summary>
public static class OrderLinkCode
{
    public const int Length = 22;
    private const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public static string New() => RandomNumberGenerator.GetString(Letters, Length);

    public static bool IsOne(string? code) => code is { Length: Length } && code.All(Letters.Contains);

    /// <summary>What the server keeps of an order's link, so its database never holds a working one.</summary>
    public static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code)));
}

/// <param name="Name">Where it hangs: "Door", "Counter", "Facebook page".</param>
public sealed record StoreOrderPoster(Guid Id, Guid TenantId, Guid BranchId, string Name, bool Enabled);

/// <summary>A branch as customers may see it.</summary>
public sealed record StoreOrderBranch(Guid Id, string Name, string? Address, string TimeZone, StoreOrderSettings Settings);

public sealed record StoreOrderStore(string Name, IReadOnlyList<StoreOrderBranch> Branches);

/// <summary>Where the orders of a link are: a counter of a business.</summary>
public sealed record StoreOrderLink(Guid TenantId, Guid DeviceId);

/// <summary>The server's side of QR orders: posters, branches, and which counter has which order. No names, numbers or items.</summary>
public interface ICloudStoreOrders
{
    /// <summary>Order links are kept this long, for the count on the portal. They work much shorter.</summary>
    static readonly TimeSpan CountedFor = TimeSpan.FromDays(30);

    static readonly TimeSpan LinkWorksFor = TimeSpan.FromHours(48);

    /// <summary>Found by its secret before the business is known.</summary>
    Task<StoreOrderPoster?> FindPosterAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>The business's branches that take orders. Switched-off and closed-down ones are left out.</summary>
    Task<StoreOrderStore> StoreAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task AddLinkAsync(StoreOrderPoster poster, Guid branchId, Guid deviceId, string link, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<StoreOrderLink?> FindLinkAsync(string link, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Takes the place of what this counter's orders held before.</summary>
    Task SetHoldsAsync(Guid tenantId, Guid branchId, Guid deviceId, IReadOnlyList<StoreHoldDto> holds, CancellationToken cancellationToken = default);
}
