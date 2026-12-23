using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Cloud.Api.Auth;
using UniversalPOS.Contracts.System;

namespace UniversalPOS.Cloud.Api.Controllers;

[ApiController]
public sealed class HealthController(HealthCheckService healthChecks, IClock clock) : ControllerBase
{
    private static readonly string Version =
        typeof(HealthController).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.0";

    /// <summary>API + PostgreSQL health. Used by devices to decide whether the cloud is reachable.</summary>
    [HttpGet("api/health")]
    [EnableRateLimiting(RateLimitPolicies.Open)]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<HealthResponse>> Get(CancellationToken cancellationToken)
    {
        var report = await healthChecks.CheckHealthAsync(cancellationToken);
        var dbOk = report.Entries.TryGetValue("postgres", out var db) && db.Status == Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy;
        var response = new HealthResponse(
            dbOk ? Contracts.System.HealthStatus.Healthy : Contracts.System.HealthStatus.Unhealthy,
            dbOk ? "OK" : "Unavailable",
            Version,
            clock.UtcNow);
        return dbOk ? Ok(response) : StatusCode(StatusCodes.Status503ServiceUnavailable, response);
    }

    /// <summary>Public liveness check: process is up. Touches no data.</summary>
    [HttpGet("health")]
    public IActionResult Live() => Ok(new { status = "alive" });
}
