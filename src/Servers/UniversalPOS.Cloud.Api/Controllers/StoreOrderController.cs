using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Application.Sync;
using UniversalPOS.Cloud.Api.Auth;
using UniversalPOS.Cloud.Api.SelfOrdering;
using UniversalPOS.Cloud.Api.StoreOrders;
using UniversalPOS.Contracts.SelfOrdering;
using UniversalPOS.Contracts.StoreOrders;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Cloud.Api.Controllers;

/// <summary>
/// QR orders for the Store (docs/SPRINT-48.md). Customers reach only <c>/</c>, <c>/s/</c>, <c>/o/</c> and <c>/a/</c>, on their own address (<see cref="OrderHosts"/>),
/// without signing in. The server finds the poster's branch and its counter, checks that a person is ordering, and passes the call on. The counter decides everything else;
/// what the customer wrote is never kept or logged here.
/// </summary>
[ApiController]
public sealed class StoreOrderController(StoreOrderRelay relay, StoreOrderBook book, StoreOrderLimits limits, OrderingOptions options, IOrderHumanCheck human,
    ICloudStoreOrders orders, ITenantScope tenants, StoreChangeSignal changes, TimeProvider time) : ControllerBase
{
    private const int MaxOrderBytes = 64 * 1024;

    /// <summary>"__Host-": only this address can set or read it, and only over HTTPS.</summary>
    internal const string PhoneCookie = "__Host-phone";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---- The counter ----
    /// <summary>The counter brings its answers and waits up to 20 seconds for the next calls.</summary>
    [HttpPost("api/storeorders/till")]
    [Authorize(Policy = DeviceAuthorization.DevicePolicy)]
    [EnableRateLimiting(RateLimitPolicies.Till)]
    [RequestSizeLimit(4 * 1024 * 1024)]
    public async Task<ActionResult<TillPollResponse>> Till(StoreTillPollRequest request, CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        if (request.Answers is not { Count: <= PhoneRelay.MaxCallsPerPoll } || request.Answers.Any(a => a is not { Body: not null, Type: not null }))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "The request is not complete.");
        }

        return await relay.PollAsync(device.DeviceId, request, cancellationToken);
    }

    /// <summary>What this counter's accepted orders hold now. The other counters of the branch hear of it at once.</summary>
    [HttpPut("api/storeorders/holds")]
    [Authorize(Policy = DeviceAuthorization.DevicePolicy)]
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    public async Task<IActionResult> Holds(StoreHoldsRequest request, CancellationToken cancellationToken)
    {
        if (DeviceClaims.Read(User) is not { } device)
        {
            return Unauthorized();
        }

        var latest = time.GetUtcNow() + ICloudStoreOrders.LinkWorksFor;
        if (request.Holds is not { Count: <= StoreHoldsRequest.MaxHolds } holds
            || holds.Any(h => h is null || h.OrderId == Guid.Empty || h.ProductId == Guid.Empty || h.Quantity is <= 0 or > 1_000_000 || h.Until > latest
                || !Enum.TryParse<BusinessArea>(h.Area, out var area) || !BusinessAreas.Each(BusinessArea.All).Contains(area))
            || holds.DistinctBy(h => (h.OrderId, h.ProductId, h.Area)).Count() != holds.Count)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: "The held items are not complete.");
        }

        await orders.SetHoldsAsync(device.TenantId, device.BranchId, device.DeviceId, holds, cancellationToken);
        changes.Notify(device.TenantId, [device.BranchId], false);
        return Ok(new { });
    }

    // ---- Pages ----
    [HttpGet("/")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public IActionResult Home() => File("home.html");

    [HttpGet("a/{name:maxlength(40)}")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public IActionResult Asset(string name) => name.EndsWith(".html", StringComparison.Ordinal) ? NotFound() : File(name);

    /// <summary>The same page for every link: what it finds, it asks for. So a wrong link looks no different from here.</summary>
    [HttpGet("s/{code:maxlength(64)}")]
    [HttpGet("o/{code:maxlength(64)}")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public IActionResult Page(string code)
    {
        if (PhoneId() is null)
        {
            Response.Cookies.Append(PhoneCookie, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
                new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromDays(2) });
        }

        return File("index.html");
    }

    // ---- A store ----
    /// <summary>The store behind a poster: its branches, whether they take orders now, and the pick-up times.</summary>
    [HttpGet("s/{code:maxlength(64)}/info")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public async Task<IActionResult> Info(string code, CancellationToken cancellationToken)
    {
        if (await book.FindAsync(code, orders, tenants, false, cancellationToken) is not { } poster)
        {
            return Refuse(StatusCodes.Status404NotFound, "off");
        }

        var now = time.GetUtcNow();
        return Answer(new
        {
            store = poster.Store.Name,
            captcha = options.Turnstile.SiteKey,
            home = poster.Branches.FirstOrDefault(b => b.Id == poster.Poster.BranchId) is { } own ? poster.KeyOf(own) : null,
            branches = poster.Branches.Select(b =>
            {
                var times = Times(b, now);
                return new
                {
                    key = poster.KeyOf(b), name = b.Name, address = b.Address, opens = b.Settings.OpensAt, closes = b.Settings.ClosesAt, phone = b.Settings.Phone,
                    email = b.Settings.Email, answerMinutes = b.Settings.AnswerMinutes, state = IsTaking(b) ? times.Count > 0 ? "open" : "closed" : "off", times,
                };
            }).ToList(),
        });
    }

    [HttpGet("s/{code:maxlength(64)}/{branch:length(12)}/items")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public async Task<IActionResult> Items(string code, string branch, CancellationToken cancellationToken) =>
        await CounterAsync(code, branch, false, cancellationToken) is { } counter ? await AskAsync(counter.Device, "menu", null, cancellationToken) : Closed();

    [HttpGet("s/{code:maxlength(64)}/{branch:length(12)}/photo/{name:maxlength(200)}")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public async Task<IActionResult> Photo(string code, string branch, string name, CancellationToken cancellationToken) =>
        await CounterAsync(code, branch, false, cancellationToken) is { } counter ? await AskAsync(counter.Device, "photo/" + name, null, cancellationToken) : NotFound();

    /// <summary>A cart's prices and what is sold out, at this branch now.</summary>
    [HttpPost("s/{code:maxlength(64)}/{branch:length(12)}/check")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    [RequestSizeLimit(MaxOrderBytes)]
    [Consumes("application/json")]
    public async Task<IActionResult> Check(string code, string branch, [FromBody] JsonElement cart, CancellationToken cancellationToken)
    {
        if (!IsOwnPage())
        {
            return Refuse(StatusCodes.Status403Forbidden, "page");
        }

        return await CounterAsync(code, branch, false, cancellationToken) is { } counter
            ? await AskAsync(counter.Device, "check", JsonSerializer.SerializeToUtf8Bytes(cart), cancellationToken) : Closed();
    }

    /// <param name="Order">For the counter; only passed on.</param>
    /// <param name="Captcha">What Cloudflare gave the page.</param>
    public sealed record SendRequest(JsonElement Order, string? Captcha);

    [HttpPost("s/{code:maxlength(64)}/{branch:length(12)}/orders")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    [RequestSizeLimit(MaxOrderBytes)]
    [Consumes("application/json")]
    public async Task<IActionResult> Send(string code, string branch, SendRequest request, CancellationToken cancellationToken)
    {
        var address = HttpContext.Connection.RemoteIpAddress;
        if (!IsOwnPage() || PhoneId() is null)
        {
            return Refuse(StatusCodes.Status403Forbidden, "page");
        }

        if (!options.IsReady)
        {
            return Closed();
        }

        if (!limits.MayTry(address))
        {
            return Refuse(StatusCodes.Status429TooManyRequests, "busy");
        }

        if (await CounterAsync(code, branch, true, cancellationToken) is not { } counter)
        {
            return Closed();
        }

        if (!await human.PassedAsync(request.Captcha, address?.ToString(), cancellationToken))
        {
            return Refuse(StatusCodes.Status422UnprocessableEntity, "captcha");
        }

        if (!limits.MaySend(counter.Poster.Poster.Id, counter.Branch.Id))
        {
            return Refuse(StatusCodes.Status429TooManyRequests, "busy");
        }

        var body = JsonSerializer.SerializeToUtf8Bytes(new StoreOrderSent(request.Order, counter.Poster.Poster.Name), Json);
        if (await relay.AskAsync(counter.Device, "POST", "orders", PhoneId()!, DeviceAuthorization.ClientIp(address), body, cancellationToken) is not { } answer)
        {
            return Closed();
        }

        if (answer.Status != StatusCodes.Status200OK)
        {
            return Pass(answer);
        }

        if (Read(answer.Body) is not { } taken || !OrderLinkCode.IsOne(taken.Link))
        {
            return StatusCode(StatusCodes.Status502BadGateway);
        }

        // Sent again after a lost answer, the counter gives the same order and link.
        await orders.AddLinkAsync(counter.Poster.Poster, counter.Branch.Id, counter.Device, taken.Link, time.GetUtcNow(), cancellationToken);
        return Answer(new { taken.Code, taken.Link });
    }

    // ---- One order ----
    [HttpGet("o/{code:maxlength(64)}/status")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public Task<IActionResult> Status(string code, CancellationToken cancellationToken) => AskAboutAsync(code, "status/" + code, null, cancellationToken);

    [HttpGet("o/{code:maxlength(64)}/photo/{name:maxlength(200)}")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    public Task<IActionResult> OrderPhoto(string code, string name, CancellationToken cancellationToken) => AskAboutAsync(code, "photo/" + name, null, cancellationToken);

    [HttpPost("o/{code:maxlength(64)}/cancel")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Menu)]
    [RequestSizeLimit(1024)]
    [Consumes("application/json")]
    public async Task<IActionResult> Cancel(string code, [FromBody] JsonElement nothing, CancellationToken cancellationToken) =>
        IsOwnPage() ? await AskAboutAsync(code, "cancel/" + code, [], cancellationToken) : Refuse(StatusCodes.Status403Forbidden, "page");

    // ---- How ----
    private async Task<IActionResult> AskAboutAsync(string code, string path, byte[]? body, CancellationToken ct)
    {
        if (!OrderLinkCode.IsOne(code) || await orders.FindLinkAsync(code, time.GetUtcNow(), ct) is not { } link)
        {
            return Refuse(StatusCodes.Status404NotFound, "gone");
        }

        return await AskAsync(link.DeviceId, path, body, ct);
    }

    private sealed record Counter(OpenPoster Poster, StoreOrderBranch Branch, Guid Device);

    /// <summary>The counter that gets the orders of this branch, when it takes them now.</summary>
    private async Task<Counter?> CounterAsync(string code, string branch, bool fresh, CancellationToken ct) =>
        await book.FindAsync(code, orders, tenants, fresh, ct) is { } poster && poster.Branch(branch) is { } found && IsTaking(found)
        && Times(found, time.GetUtcNow()).Count > 0 ? new Counter(poster, found, found.Settings.CounterId!.Value) : null;

    /// <summary>Ready means: an address and the CAPTCHA keys too, so nobody fills a cart that can't be sent.</summary>
    private bool IsTaking(StoreOrderBranch b) => options.IsReady && b.Settings.CounterId is { } counter && relay.TakesOrders(counter);

    private static IReadOnlyList<int> Times(StoreOrderBranch b, DateTimeOffset now) =>
        StoreOrderHours.PickUpTimes(b.Settings.OpensAt, b.Settings.ClosesAt, StoreOrderHours.Now(b.TimeZone, now));

    private async Task<IActionResult> AskAsync(Guid device, string path, byte[]? body, CancellationToken ct)
    {
        var address = DeviceAuthorization.ClientIp(HttpContext.Connection.RemoteIpAddress);
        if (await relay.AskAsync(device, body is null ? "GET" : "POST", path, PhoneId() ?? string.Empty, address, body, ct) is not { } answer)
        {
            return Refuse(StatusCodes.Status503ServiceUnavailable, "offline");
        }

        if (path == "menu" && answer.Status == StatusCodes.Status200OK)
        {
            var tag = $"\"{Convert.ToHexString(SHA256.HashData(answer.Body))[..24]}\"";
            Response.Headers.ETag = tag;
            if (Request.Headers.IfNoneMatch == tag)
            {
                return StatusCode(StatusCodes.Status304NotModified);
            }
        }

        return Pass(answer, path.StartsWith("photo/", StringComparison.Ordinal));
    }

    /// <summary>Whatever a counter sends is only ever data or a picture here.</summary>
    private FileContentResult Pass(PhoneAnswerDto answer, bool isPhoto = false)
    {
        Protect(isPhoto && answer.Status == StatusCodes.Status200OK ? "private, max-age=86400" : "no-store");
        Response.StatusCode = answer.Status is >= 200 and < 600 and not 304 ? answer.Status : StatusCodes.Status502BadGateway;
        return base.File(answer.Body, isPhoto && answer.Type is "image/jpeg" or "image/png" ? answer.Type : "application/json");
    }

    private IActionResult File(string name)
    {
        if (StorePage.Find(name) is not { } file)
        {
            return NotFound();
        }

        Protect(name.EndsWith(".woff2", StringComparison.Ordinal) ? "public, max-age=604800" : "no-cache");
        Response.Headers.ETag = file.Tag;
        return Request.Headers.IfNoneMatch == file.Tag ? StatusCode(StatusCodes.Status304NotModified) : base.File(file.Body, file.Type);
    }

    private JsonResult Answer(object value)
    {
        Protect("no-store");
        return new JsonResult(value, Json);
    }

    private ObjectResult Refuse(int status, string code)
    {
        Protect("no-store");
        return StatusCode(status, new { code });
    }

    private ObjectResult Closed() => Refuse(StatusCodes.Status503ServiceUnavailable, "closed");

    private void Protect(string cache)
    {
        var headers = Response.Headers;
        headers.ContentSecurityPolicy = StorePage.Policy;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer"; // the link is a secret: it must not reach Cloudflare or anyone else
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["X-Robots-Tag"] = "noindex, nofollow";
        headers.CacheControl = cache;
    }

    /// <summary>Browsers say where a request comes from; one from another site is refused. Not every old browser says it.</summary>
    private bool IsOwnPage() => Request.Headers["Sec-Fetch-Site"].ToString() is "" or "same-origin";

    private string? PhoneId() => Request.Cookies[PhoneCookie] is { Length: 32 } id && id.All(char.IsAsciiHexDigit) ? id : null;

    private static StoreOrderTaken? Read(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize<StoreOrderTaken>(body, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
