using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using UniversalPOS.Cloud.Api.Auth;
using UniversalPOS.Cloud.Api.SelfOrdering;
using UniversalPOS.Contracts.SelfOrdering;
using UniversalPOS.Infrastructure.SelfOrdering;

namespace UniversalPOS.Cloud.Api.Controllers;

/// <summary>
/// The QR menu over the internet (docs/SPRINT-19.md, step 3). The only part of the server that customers reach without signing in: it
/// never opens the database, gives out our own page, and passes four kinds of requests to the till the QR code belongs to.
/// </summary>
[ApiController]
public sealed class SelfOrderController(PhoneRelay relay) : ControllerBase
{
    private const int MaxOrderBytes = 64 * 1024;
    private const string PhoneCookie = "phone";
    private const string Counter = "Please order at the counter.";

    /// <summary>The till brings its answers and waits up to 20 seconds for the next calls.</summary>
    [HttpPost("api/selforder/till")]
    [Authorize(Policy = DeviceAuthorization.DevicePolicy)]
    [EnableRateLimiting(RateLimitPolicies.Till)]
    [RequestSizeLimit(4 * 1024 * 1024)]
    public async Task<ActionResult<TillPollResponse>> Till(TillPollRequest request, CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        if (request.Token is not { Length: 16 } || request.Answers is not { Count: <= PhoneRelay.MaxCallsPerPoll } || request.Answers.Any(a => a is not { Body: not null, Type: not null }))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "The request is not complete.");
        }

        return await relay.PollAsync(device.DeviceId, request, cancellationToken);
    }

    /// <summary>The page, with the till's id and its secret in the address.</summary>
    [HttpGet("api/m/{device:length(32)}/{token:length(16)}/{file?}")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public async Task<IActionResult> Get(string device, string token, string? file, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(device, "N", out var till) || !relay.MayBeValid(till, token))
        {
            return Page(OrderPage.Gone);
        }

        if (file is null && Request.Path.Value?.EndsWith('/') != true)
        {
            return Page(OrderPage.Gone); // half an address; the page would look for its files in the wrong place
        }

        if (OrderPage.Find(file ?? "index.html") is { } page)
        {
            if (file is null && PhoneId() is null)
            {
                Response.Cookies.Append(PhoneCookie, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
                    new CookieOptions { HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/api/m/", MaxAge = TimeSpan.FromDays(1) });
            }

            return Page(page);
        }

        return file == "menu" ? await AskAsync(till, token, "menu", null, cancellationToken) : NotFound();
    }

    [HttpGet("api/m/{device:length(32)}/{token:length(16)}/photo/{name:maxlength(200)}")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public Task<IActionResult> Photo(string device, string token, string name, CancellationToken cancellationToken) =>
        Guid.TryParseExact(device, "N", out var till) ? AskAsync(till, token, "photo/" + name, null, cancellationToken) : Task.FromResult<IActionResult>(NotFound());

    [HttpPost("api/m/{device:length(32)}/{token:length(16)}/{what:regex(^(price|orders)$)}")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    [RequestSizeLimit(MaxOrderBytes)]
    public async Task<IActionResult> Post(string device, string token, string what, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(device, "N", out var till))
        {
            return NotFound();
        }

        if (Request.ContentLength is not (>= 0 and <= MaxOrderBytes)) // pages always say how long it is
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var body = new byte[Request.ContentLength.Value];
        await Request.Body.ReadExactlyAsync(body, cancellationToken);
        return await AskAsync(till, token, what, body, cancellationToken);
    }

    private async Task<IActionResult> AskAsync(Guid till, string token, string path, byte[]? body, CancellationToken ct)
    {
        var address = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (await relay.AskAsync(till, token, body is null ? "GET" : "POST", path, PhoneId() ?? address, address, body, ct) is not { } answer)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { code = "offline", message = Counter });
        }

        // This address is also the owner's portal: whatever a till sends, it is only ever data or a picture here.
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = path.StartsWith("photo/", StringComparison.Ordinal) && answer.Status == 200 ? "private, max-age=86400" : "no-cache";
        Response.StatusCode = answer.Status is >= 200 and < 600 and not 304 ? answer.Status : StatusCodes.Status502BadGateway;
        if (path == "menu" && answer.Status == 200)
        {
            var tag = $"\"{Convert.ToHexString(SHA256.HashData(answer.Body))[..24]}\"";
            Response.Headers.ETag = tag;
            if (Request.Headers.IfNoneMatch == tag)
            {
                return StatusCode(StatusCodes.Status304NotModified);
            }
        }

        return File(answer.Body, answer.Type is "image/jpeg" or "image/png" ? answer.Type : "application/json");
    }

    private string? PhoneId() => Request.Cookies[PhoneCookie] is { Length: 32 } id && id.All(char.IsAsciiHexDigit) ? id : null;

    private FileContentResult Page(SmallHttpReply page)
    {
        foreach (var (name, value) in page.Headers ?? [])
        {
            Response.Headers[name] = value;
        }

        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.StatusCode = page.Status;
        return File(page.Body, page.ContentType);
    }
}
