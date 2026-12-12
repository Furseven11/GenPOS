namespace UniversalPOS.Contracts.System;

public static class HealthStatus
{
    public const string Healthy = "Healthy";
    public const string Unhealthy = "Unhealthy";
}

/// <summary>Result of <c>GET /api/health</c>. Contains no secrets or infrastructure details.</summary>
public sealed record HealthResponse(string Status, string Database, string Version, DateTimeOffset ServerTime)
{
    public bool IsHealthy => Status == HealthStatus.Healthy;
}
