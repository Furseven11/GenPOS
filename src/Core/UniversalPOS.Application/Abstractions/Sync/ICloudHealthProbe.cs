namespace UniversalPOS.Application.Abstractions.Sync;

/// <summary>Is the Cloud API reachable (not just "is there Wi-Fi")?</summary>
public interface ICloudHealthProbe
{
    Task<CloudReachability> CheckAsync(CancellationToken cancellationToken = default);
}

public enum CloudReachabilityState
{
    Reachable = 1,
    ApiUnhealthy = 2,
    Unreachable = 3,
    NotConfigured = 4,
}

public sealed record CloudReachability(CloudReachabilityState State, DateTimeOffset CheckedAt, string? Detail = null)
{
    public bool IsReachable => State == CloudReachabilityState.Reachable;
}
