using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Cloud.Api.Auth;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Cloud.Api.Controllers;

[ApiController]
[Route("api/sync")]
[Authorize(Policy = DeviceAuthorization.DevicePolicy)]
public sealed class SyncController(
    ReceivePushBatchHandler pushHandler,
    PullMasterHandler pullHandler,
    TransferSyncHandler transfers,
    GadgetSyncHandler gadgets,
    ContinueCounterHandler counters,
    ICloudStockLog stock,
    ICloudStockHolds holds,
    StoreChangeSignal changes,
    Sync.InboxWake inbox,
    RecordDeviceVersionHandler versions,
    ReceiveDeviceLogHandler logs,
    PictureSyncHandler pictures,
    IValidator<PushBatchRequest> validator,
    ICloudDeviceStore devices,
    IDeviceSignatureVerifier signatures) : ControllerBase
{
    public const int MaxBodyBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Stores pushed events idempotently in <c>sync.sync_inbox</c>; the inbox processor turns them into cloud tables.
    /// Only enrolled devices may push; the device (and so tenant and branch) comes from the access token. The body must be
    /// signed by the device's own key (<see cref="DeviceSigning.PushPayload"/>, header <see cref="DeviceSigning.PushSignatureHeader"/>),
    /// so a stolen access token alone cannot upload anything.
    /// </summary>
    [HttpPost("push")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [RequestSizeLimit(MaxBodyBytes)]
    [Consumes("application/json")]
    [ProducesResponseType<PushBatchResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PushBatchResponse>> Push(CancellationToken cancellationToken)
    {
        var device = DeviceClaims.Read(User);
        if (device is null)
        {
            return Unauthorized();
        }

        if (await SignedBodyAsync(device.Value.DeviceId, cancellationToken) is not { } body)
        {
            return BadSignature();
        }

        PushBatchRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<PushBatchRequest>(body, Json);
        }
        catch (JsonException)
        {
            request = null;
        }

        if (request is null)
        {
            return Problem(detail: "The batch is not valid JSON.", statusCode: StatusCodes.Status400BadRequest);
        }

        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationProblem(new ValidationProblemDetails(validation.ToDictionary()));
        }

        if (request.DeviceId != device.Value.DeviceId)
        {
            return Problem(detail: "The batch's device does not match the authenticated device.", statusCode: StatusCodes.Status403Forbidden);
        }

        var response = await pushHandler.HandleAsync(device.Value.DeviceId, device.Value.TenantId, device.Value.BranchId, request, cancellationToken);
        inbox.Wake(); // the store's other tills wait for it
        await versions.HandleAsync(device.Value.DeviceId, request.AppVersion, cancellationToken); // portal shows the version it runs now
        return Ok(response);
    }

    /// <summary>
    /// Sprint 35: new lines of this device's audit trail, for the owner's Logs page. Signed like an upload. The same line sent twice is
    /// filed once, and only the facts in <see cref="DeviceLogFacts.Known"/> are kept.
    /// </summary>
    [HttpPost("logs")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [RequestSizeLimit(1024 * 1024)]
    [Consumes("application/json")]
    [ProducesResponseType<DeviceLogResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<DeviceLogResponse>> Logs(CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        if (await SignedBodyAsync(device.DeviceId, cancellationToken) is not { } body)
        {
            return BadSignature();
        }

        DeviceLogRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<DeviceLogRequest>(body, Json);
        }
        catch (JsonException)
        {
            request = null;
        }

        return request?.Entries is not { Count: > 0 and <= DeviceLogRequest.MaxEntries }
            ? Problem(detail: "The log is not in the right form.", statusCode: StatusCodes.Status400BadRequest)
            : Ok(await logs.HandleAsync(device.DeviceId, device.TenantId, device.BranchId, request, cancellationToken));
    }

    /// <summary>
    /// Sprint 41: which product pictures the owner changed, which of them are here now, and which this device should lend to the others.
    /// Signed like an upload.
    /// </summary>
    [HttpPost("pictures")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [RequestSizeLimit(512 * 1024)]
    [Consumes("application/json")]
    [ProducesResponseType<PictureSyncResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PictureSyncResponse>> Pictures(CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        if (await SignedBodyAsync(device.DeviceId, cancellationToken) is not { } body)
        {
            return BadSignature();
        }

        PictureSyncRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<PictureSyncRequest>(body, Json);
        }
        catch (JsonException)
        {
            request = null;
        }

        if (request is null || request.Have?.Count > PictureSyncRequest.MaxKeys || request.Need?.Count > PictureSyncRequest.MaxKeys)
        {
            return Problem(detail: "The list of pictures is not in the right form.", statusCode: StatusCodes.Status400BadRequest);
        }

        var (answer, wake) = await pictures.HandleAsync(device.TenantId, device.DeviceId, request, cancellationToken);
        if (wake)
        {
            changes.Notify(device.TenantId, [], other: true);
        }

        return Ok(answer);
    }

    /// <summary>Sprint 41: one picture, while it is here. A device only reaches its own business's.</summary>
    [HttpGet("pictures/{productId:guid}/{hash:length(64)}")]
    [EnableRateLimiting(RateLimitPolicies.Till)]
    public async Task<IActionResult> Picture(Guid productId, string hash, CancellationToken cancellationToken)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return await pictures.ReadAsync(device.TenantId, new PictureKey(productId, hash), cancellationToken) is { } content ? File(content, "image/jpeg") : NotFound();
    }

    /// <summary>Sprint 41: a device lends a picture to the others. Only one that is waited for, and only the very picture the owner chose.</summary>
    [HttpPut("pictures/{productId:guid}/{hash:length(64)}")]
    [EnableRateLimiting(RateLimitPolicies.Till)]
    [RequestSizeLimit(ProductPictures.MaxBytes)]
    public async Task<IActionResult> GivePicture(Guid productId, string hash, CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        if (await SignedBodyAsync(device.DeviceId, cancellationToken) is not { } body)
        {
            return BadSignature();
        }

        return await pictures.GiveAsync(device.TenantId, new PictureKey(productId, hash), body, cancellationToken)
            ? Ok(new { })
            : Problem(detail: "Nobody waits for this picture, or it is not the one the owner chose.", statusCode: StatusCodes.Status409Conflict);
    }

    /// <summary>
    /// Sprint 10 Step 3: the business's master data (units, categories, brands, price lists, products, prices) changed after
    /// <paramref name="after"/>, oldest first. Only active, enrolled devices; the business comes from the token.
    /// </summary>
    [HttpGet("pull")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<PullResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PullResponse>> Pull([FromQuery] long after = 0, [FromQuery] int max = PullMasterHandler.MaxPage,
        CancellationToken cancellationToken = default)
    {
        var device = DeviceClaims.Read(User);
        if (device is null)
        {
            return Unauthorized();
        }

        var credential = await devices.GetCredentialAsync(device.Value.DeviceId, cancellationToken);
        if (credential is not { Status: DeviceCredentialStatus.Active })
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        // Every sync ends here, also with nothing to upload: the portal sees that the device is connected.
        await versions.HandleAsync(device.Value.DeviceId, Request.Headers[DeviceSigning.AppVersionHeader].ToString(), cancellationToken);
        return Ok(await pullHandler.HandleAsync(device.Value.TenantId, device.Value.DeviceId, after, max, cancellationToken));
    }

    /// <summary>Sprint 13: what happened to the stock transfers this device's store sends or receives, oldest first.</summary>
    [HttpGet("pull/transfers")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<PullResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PullResponse>> PullTransfers([FromQuery] long after = 0, [FromQuery] int max = PullMasterHandler.MaxPage,
        CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(await transfers.PullAsync(device.TenantId, device.BranchId, after, max, cancellationToken));
    }

    /// <summary>Sprint 14: serials, quotations, jobs, reservations and installments of this device's store, oldest first.</summary>
    [HttpGet("pull/store")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<PullResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PullResponse>> PullStore([FromQuery] long after = 0, [FromQuery] int max = PullMasterHandler.MaxPage,
        CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(await gadgets.PullAsync(device.TenantId, device.BranchId, after, max, cancellationToken));
    }

    /// <summary>
    /// Sprint 20: the stock changes and reorder levels of this device's store, from all its devices, oldest first. Also its own: a device
    /// restored from an older backup gets back what it uploaded since.
    /// </summary>
    [HttpGet("pull/stock")]
    [EnableRateLimiting(RateLimitPolicies.Till)]
    [ProducesResponseType<StockPullResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<StockPullResponse>> PullStock([FromQuery] long after = 0, [FromQuery] int max = PullMasterHandler.MaxPage,
        CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(await stock.AfterAsync(device.TenantId, device.BranchId, Math.Max(0, after), Math.Clamp(max, 1, PullMasterHandler.MaxPage), cancellationToken));
    }

    /// <summary>Sprint 20: the store's stock as the server adds it up, for the device's own check.</summary>
    [HttpGet("pull/stock/totals")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<StockTotalsResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<StockTotalsResponse>> StockTotals(CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(await stock.TotalsAsync(device.TenantId, device.BranchId, cancellationToken));
    }

    /// <summary>Sprint 20: the other tills of the store and when they last synced, asked before a stock count.</summary>
    [HttpGet("tills")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<StoreTillsResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<StoreTillsResponse>> Tills(CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(new StoreTillsResponse(DateTimeOffset.UtcNow, await stock.OtherTillsAsync(device.TenantId, device.BranchId, device.DeviceId, cancellationToken)));
    }

    /// <summary>
    /// Sprint 20: waits up to 20 seconds for something new in this device's store and says what to download. Carries no data, and holds
    /// no database connection while it waits.
    /// </summary>
    [HttpGet("changes")]
    [EnableRateLimiting(RateLimitPolicies.Till)]
    [ProducesResponseType<ChangesResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<ChangesResponse>> Changes([FromQuery] string? token = null, CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(await changes.WaitAsync(device.TenantId, device.BranchId, token is { Length: > 100 } ? null : token, StoreChangeSignal.WaitTime, cancellationToken));
    }

    /// <summary>
    /// Sprint 21: this till's cart has these almost-out items; the answer says what it can sell. Decided one till at a time, so two tills
    /// never both get the last piece.
    /// </summary>
    [HttpPut("holds")]
    [EnableRateLimiting(RateLimitPolicies.Till)]
    [RequestSizeLimit(256 * 1024)]
    [ProducesResponseType<StockHoldResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<StockHoldResponse>> Hold(StockHoldRequest request, CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        if (request.Items is not { Count: <= StockHoldRequest.MaxItems } || request.Sold is not { Count: <= StockHoldRequest.MaxSold }
            || request.Items.Any(i => i.ProductId == Guid.Empty || !Usual(i.Quantity)) || request.Items.DistinctBy(i => i.ProductId).Count() != request.Items.Count
            || request.Sold.Any(s => s.ProductId == Guid.Empty || s.MovementId == Guid.Empty || !Usual(s.Quantity))
            || request.Sold.DistinctBy(s => s.MovementId).Count() != request.Sold.Count)
        {
            return Problem(detail: "The list of items is not valid.", statusCode: StatusCodes.Status400BadRequest);
        }

        return Ok(await holds.HoldAsync(device.TenantId, device.BranchId, device.DeviceId, request, DateTimeOffset.UtcNow, cancellationToken));

        static bool Usual(decimal quantity) => quantity is > 0 and < 1_000_000_000m;
    }

    /// <summary>Sprint 21: turns the store's last-piece check on or off. The till checks the person's right, as with every upload.</summary>
    [HttpPut("last-piece")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<LastPieceRules>(StatusCodes.Status200OK)]
    public async Task<ActionResult<LastPieceRules>> SetLastPiece(SetLastPieceRulesRequest request, CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        if (request.AlmostOut is <= 0 or > LastPieceRules.MaxAlmostOut || request.UserId == Guid.Empty)
        {
            return Problem(detail: "The numbers are not valid.", statusCode: StatusCodes.Status400BadRequest);
        }

        var rules = await holds.SetRulesAsync(device.TenantId, device.BranchId, device.DeviceId, request, DateTimeOffset.UtcNow, cancellationToken);
        changes.Notify(device.TenantId, [device.BranchId], false); // the other tills follow within seconds
        return Ok(rules);
    }

    /// <summary>Sprint 14: a serial number in every store of the business, without the names of the other stores' customers.</summary>
    [HttpGet("serials")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<SerialLookupResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<SerialLookupResponse>> FindSerial([FromQuery] string? serial, CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(await gadgets.FindSerialAsync(device.TenantId, serial, cancellationToken));
    }

    /// <summary>
    /// Sprint 13: the sending device asks to call a transfer off. 409 with the reason once the other store received it; 404 when
    /// the transfer was not uploaded yet. Asking again gives the same answer.
    /// </summary>
    [HttpPost("transfers/{transferId:guid}/cancel")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<CancelTransferResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<CancelTransferResponse>> CancelTransfer(Guid transferId, CancelTransferRequest request,
        CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        try
        {
            var answer = await transfers.CancelAsync(device.TenantId, device.BranchId, device.DeviceId, transferId, request, cancellationToken);
            return answer is null
                ? Problem(detail: "The transfer was not received by the server yet.", statusCode: StatusCodes.Status404NotFound)
                : Ok(answer);
        }
        catch (CancelTransferException ex)
        {
            return Problem(type: DeviceProblemTypes.Conflict, detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (Domain.Common.DomainException ex)
        {
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Sprint 10 Step 3c: the other counters of this device's store, with their last uploaded numbers.</summary>
    [HttpGet("counters")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<CounterChoicesResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<CounterChoicesResponse>> Counters(CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        return Ok(await counters.ChoicesAsync(device.TenantId, device.BranchId, device.DeviceId, cancellationToken));
    }

    /// <summary>
    /// Sprint 10 Step 3c: this (new) counter continues a blocked counter of its store: returns that counter's last numbers and
    /// totals and records the continuation, once per counter. 409 with the reason when a rule says no.
    /// </summary>
    [HttpPost("counters/{fromDeviceId:guid}/continue")]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [ProducesResponseType<TakeOverResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<TakeOverResponse>> Continue(Guid fromDeviceId, CancellationToken cancellationToken = default)
    {
        if (await ActiveDeviceAsync(cancellationToken) is not { } device)
        {
            return Problem(detail: "This device is blocked.", statusCode: StatusCodes.Status401Unauthorized);
        }

        try
        {
            return Ok(await counters.ContinueAsync(device.TenantId, device.BranchId, device.DeviceId, fromDeviceId, cancellationToken));
        }
        catch (ContinueCounterException ex)
        {
            return Problem(type: DeviceProblemTypes.Conflict, detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    /// <summary>The exact bytes that were sent, because the signature covers them. Null when the device is blocked or didn't sign them.</summary>
    private async Task<byte[]?> SignedBodyAsync(Guid deviceId, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var body = buffer.ToArray();
        var signature = Request.Headers[DeviceSigning.PushSignatureHeader].ToString();
        return !string.IsNullOrEmpty(signature) && await devices.GetCredentialAsync(deviceId, ct) is { Status: DeviceCredentialStatus.Active } credential
            && signatures.Verify(credential.PublicKeySpki, DeviceSigning.PushPayload(body), signature) ? body : null;
    }

    private ObjectResult BadSignature() => Problem(detail: "The batch signature is missing or does not match this device's key.",
        statusCode: StatusCodes.Status401Unauthorized, type: "https://pos.fourseventechnology.com/problems/bad-signature");

    private async Task<(Guid DeviceId, Guid TenantId, Guid BranchId)?> ActiveDeviceAsync(CancellationToken ct)
    {
        var device = DeviceClaims.Read(User);
        if (device is null)
        {
            return null;
        }

        var credential = await devices.GetCredentialAsync(device.Value.DeviceId, ct);
        return credential is { Status: DeviceCredentialStatus.Active } ? device : null;
    }
}
