using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;

namespace UniversalPOS.Cloud.Api.Controllers;

[ApiController]
[Route("api/sync")]
public sealed class SyncController(ReceivePushBatchHandler pushHandler, IValidator<PushBatchRequest> validator) : ControllerBase
{
    /// <summary>
    /// Sprint 01 stub: stores pushed events idempotently in <c>sync.sync_inbox</c>; no processing yet.
    /// TODO(Phase 6): require device authentication; take device/tenant/branch from the token, verify the batch signature.
    /// </summary>
    [HttpPost("push")]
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

        return Ok(await pushHandler.HandleAsync(request.DeviceId, request, cancellationToken));
    }
}
