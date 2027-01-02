using System.Net;
using System.Threading.RateLimiting;
using UniversalPOS.Cloud.Api.Auth;

namespace UniversalPOS.Cloud.Api.StoreOrders;

/// <summary>
/// How many orders may be sent in 10 minutes (docs/SPRINT-48.md): from one network, with one poster, to one branch. Tries count, also those that fail the CAPTCHA.
/// On top of the limits for reading pages.
/// </summary>
public sealed class StoreOrderLimits : IDisposable
{
    private static readonly TimeSpan Time = TimeSpan.FromMinutes(10);
    private readonly PartitionedRateLimiter<string> _networks;
    private readonly PartitionedRateLimiter<Guid> _posters;
    private readonly PartitionedRateLimiter<Guid> _branches;

    public StoreOrderLimits(IConfiguration configuration)
    {
        var limits = configuration.GetSection("RateLimits");
        _networks = Create<string>(limits.GetValue("OrdersPerNetwork", 6));
        _posters = Create<Guid>(limits.GetValue("OrdersPerPoster", 30));
        _branches = Create<Guid>(limits.GetValue("OrdersPerBranch", 60));
    }

    /// <summary>Before the CAPTCHA, so that nobody can make us ask Cloudflare again and again.</summary>
    public bool MayTry(IPAddress? address) => Take(_networks, DeviceAuthorization.ClientIp(address));

    /// <summary>After the CAPTCHA, so that a program can't use up a store's orders.</summary>
    public bool MaySend(Guid poster, Guid branch) => Take(_posters, poster) && Take(_branches, branch);

    private static PartitionedRateLimiter<T> Create<T>(int permits)
        where T : notnull =>
        PartitionedRateLimiter.Create<T, T>(key => RateLimitPartition.GetFixedWindowLimiter(key,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, permits), Window = Time }));

    private static bool Take<T>(PartitionedRateLimiter<T> limiter, T key)
    {
        using var lease = limiter.AttemptAcquire(key);
        return lease.IsAcquired;
    }

    public void Dispose()
    {
        _networks.Dispose();
        _posters.Dispose();
        _branches.Dispose();
    }
}
