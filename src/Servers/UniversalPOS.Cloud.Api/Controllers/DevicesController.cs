using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Sync;
using UniversalPOS.Cloud.Api.Auth;
using UniversalPOS.Contracts.Devices;

namespace UniversalPOS.Cloud.Api.Controllers;

/// <summary>Device enrolment and device tokens (docs/SECURITY.md §3).</summary>
[ApiController]
[Route("api/devices")]
public sealed class DevicesController(
    EnrolDeviceHandler enrol,
    RefreshDeviceTokenHandler refresh,
    MoveDeviceHandler move,
    CheckDeviceCodeHandler codes,
    LeaveAccountHandler leave,
    DeviceLicenceIssuer licences,
    IServerErrorLog problems,
    ReceiveDeviceLogHandler logs,
    IClock clock) : ControllerBase
{
    /// <summary>Enrols a device with a one-time activation code.</summary>
    [HttpPost("enrol")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Enrol)]
    [RequestSizeLimit(16 * 1024)]
    [ProducesResponseType<EnrolDeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EnrolDeviceResponse>> Enrol([FromBody] EnrolDeviceRequest request, CancellationToken cancellationToken)
    {
        if (request?.Device is null || request.Device.DeviceId == Guid.Empty || string.IsNullOrWhiteSpace(request.ActivationCode) ||
            string.IsNullOrWhiteSpace(request.PublicKey) || string.IsNullOrWhiteSpace(request.Signature))
        {
            return Problem(detail: "Activation code, device, public key and signature are required.", statusCode: 400,
                type: DeviceProblemTypes.CodeInvalid);
        }

        try
        {
            return Ok(await enrol.HandleAsync(request, cancellationToken));
        }
        catch (CloudRequestException ex)
        {
            return ProblemResults.From(this, ex);
        }
    }

    /// <summary>Single-use challenge for a token refresh. The device signs it with its enrolled key.</summary>
    [HttpPost("token/nonce")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Token)]
    [RequestSizeLimit(16 * 1024)]
    [ProducesResponseType<TokenNonceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<TokenNonceResponse>> Nonce([FromBody] TokenNonceRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await refresh.IssueNonceAsync(request?.DeviceId ?? Guid.Empty, cancellationToken));
        }
        catch (CloudRequestException ex)
        {
            return ProblemResults.From(this, ex);
        }
    }

    /// <summary>Rotates the refresh token and issues a new access token.</summary>
    [HttpPost("token")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Token)]
    [RequestSizeLimit(16 * 1024)]
    [ProducesResponseType<TokenResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<TokenResponse>> Token([FromBody] RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.RefreshToken) || string.IsNullOrWhiteSpace(request.Nonce))
        {
            return Problem(detail: "Refresh token and signed challenge are required.", statusCode: 401, type: DeviceProblemTypes.TokenInvalid);
        }

        try
        {
            return Ok(await refresh.RefreshAsync(request, cancellationToken));
        }
        catch (CloudRequestException ex)
        {
            return ProblemResults.From(this, ex);
        }
    }

    /// <summary>What the business's plan allows on this device, signed. The device keeps it for when it is offline (Sprint 11).</summary>
    [HttpGet("licence")]
    [Authorize(Policy = DeviceAuthorization.DevicePolicy)]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<SignedLicence>(StatusCodes.Status200OK)]
    public async Task<ActionResult<SignedLicence>> Licence(CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        try
        {
            return Ok(await licences.IssueAsync(device.DeviceId, device.TenantId, device.BranchId, cancellationToken));
        }
        catch (CloudRequestException ex)
        {
            return ProblemResults.From(this, ex);
        }
    }

    /// <summary>
    /// Sprint 18: what went wrong inside the app on this device, for the provider's Problems page. Only names of code are taken
    /// (<see cref="AppProblemDto.IsClean"/>), so no record or typed text can get there this way.
    /// </summary>
    [HttpPost("problems")]
    [Authorize(Policy = DeviceAuthorization.DevicePolicy)]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [RequestSizeLimit(16 * 1024)]
    [ProducesResponseType<ReportAppProblemsRequest>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ReportAppProblemsRequest>> Problems([FromBody] ReportAppProblemsRequest request, CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        if (request?.Problems is not { Count: > 0 and <= AppProblemDto.MaxPerReport } reported || reported.Any(p => p is null || !p.IsClean()))
        {
            return Problem(detail: "The report is not in the right form.", statusCode: StatusCodes.Status400BadRequest);
        }

        foreach (var p in reported)
        {
            await problems.WriteAsync("app", device.TenantId, $"{p.Place}, app {p.AppVersion}", p.Kind, cancellationToken);
        }

        await logs.AddProblemsAsync(device.DeviceId, device.TenantId, device.BranchId, reported, cancellationToken);
        return Ok(request);
    }

    /// <summary>A device going to another branch: which branch the code is for and, with <c>leave</c>, the end of its present place (docs/SPRINT-30.md).</summary>
    [HttpPost("move")]
    [Authorize(Policy = DeviceAuthorization.DevicePolicy)]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [RequestSizeLimit(4 * 1024)]
    [ProducesResponseType<MoveDeviceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MoveDeviceResponse>> Move([FromBody] MoveDeviceRequest request, CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(request?.ActivationCode))
        {
            return Problem(detail: "The device code is required.", statusCode: StatusCodes.Status400BadRequest, type: DeviceProblemTypes.CodeInvalid);
        }

        try
        {
            return Ok(await move.HandleAsync(device.DeviceId, device.TenantId, device.BranchId, request, cancellationToken));
        }
        catch (CloudRequestException ex)
        {
            return ProblemResults.From(this, ex);
        }
    }

    /// <summary>Which business and branch a counter code is for (docs/SPRINT-45.md). Guessing is held back like enrolment is.</summary>
    [HttpPost("code")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Enrol)]
    [RequestSizeLimit(4 * 1024)]
    [ProducesResponseType<CheckDeviceCodeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CheckDeviceCodeResponse>> Code([FromBody] CheckDeviceCodeRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request?.ActivationCode))
        {
            return Problem(detail: "The counter code is required.", statusCode: StatusCodes.Status400BadRequest, type: DeviceProblemTypes.CodeInvalid);
        }

        try
        {
            return Ok(await codes.HandleAsync(request, cancellationToken));
        }
        catch (CloudRequestException ex)
        {
            return ProblemResults.From(this, ex);
        }
    }

    /// <summary>The signed-in device ends its own place in its account (docs/SPRINT-45.md). Which device comes from its token only.</summary>
    [HttpPost("leave")]
    [Authorize(Policy = DeviceAuthorization.DevicePolicy)]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [RequestSizeLimit(4 * 1024)]
    [ProducesResponseType<LeaveDeviceResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<LeaveDeviceResponse>> Leave([FromBody] LeaveDeviceRequest request, CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        try
        {
            await leave.HandleAsync(device.DeviceId, request?.Reset == true, cancellationToken);
            return Ok(new LeaveDeviceResponse(true));
        }
        catch (CloudRequestException ex)
        {
            return ProblemResults.From(this, ex);
        }
    }

    /// <summary>The authenticated device as the server sees it.</summary>
    [HttpGet("me")]
    [Authorize(Policy = DeviceAuthorization.DevicePolicy)]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<DeviceStatusResponse>(StatusCodes.Status200OK)]
    public ActionResult<DeviceStatusResponse> Me()
    {
        var device = DeviceClaims.Read(User);
        return device is null
            ? Unauthorized()
            : Ok(new DeviceStatusResponse(device.Value.DeviceId, device.Value.TenantId, device.Value.BranchId, "active", clock.UtcNow));
    }
}
