using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using UniversalPOS.Cloud.Api.Auth;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Cloud.Api.Controllers;

[ApiController]
[Route("api/sync")]
[Authorize(Policy = DeviceAuthorization.DevicePolicy)]
public sealed class SyncController(ReceivePushBatchHandler pushHandler, IValidator<PushBatchRequest> validator) : ControllerBase
{
    /// <summary>
    /// Stores pushed events idempotently in <c>sync.sync_inbox</c>; no processing yet (Phase 6).
    /// Only enrolled devices may push; the device (and so tenant and branch) comes from the access token.
    /// TODO(Phase 6–7): verify the batch signature.
    /// </summary>
    [HttpPost("push")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [RequestSizeLimit(4 * 1024 * 1024)]
    [ProducesResponseType<PushBatchResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PushBatchResponse>> Push([FromBody] PushBatchRequest request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationProblem(new ValidationProblemDetails(validation.ToDictionary()));
        }

        var device = DeviceClaims.Read(User);
        if (device is null)
        {
            return Unauthorized();
        }

        if (request.DeviceId != device.Value.DeviceId)
        {
            return Problem(detail: "The batch's device does not match the authenticated device.", statusCode: StatusCodes.Status403Forbidden);
        }

        return Ok(await pushHandler.HandleAsync(device.Value.DeviceId, request, cancellationToken));
    }
}
