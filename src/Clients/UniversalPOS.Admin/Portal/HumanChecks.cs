using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

namespace UniversalPOS.Admin.Portal;

/// <summary><c>Portal:Turnstile</c>: Cloudflare's free bot check. Off while the keys are empty.</summary>
public sealed class TurnstileOptions
{
    public string SiteKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;

    public bool IsConfigured => SiteKey.Length > 0 && SecretKey.Length > 0;
}

public interface IHumanCheck
{
    /// <summary>True when the visitor passed, or when the check is not switched on.</summary>
    Task<bool> PassedAsync(HttpContext http, string action);
}

public sealed partial class TurnstileCheck(HttpClient client, TurnstileOptions options, ILogger<TurnstileCheck> logger) : IHumanCheck
{
    public const string Host = "https://challenges.cloudflare.com";
    public const string FailedMessage = "The check that you are not a robot didn't pass. Wait until it shows a tick, then try again.";

    public async Task<bool> PassedAsync(HttpContext http, string action)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!options.IsConfigured)
        {
            return true;
        }

        var token = http.Request.HasFormContentType ? http.Request.Form["cf-turnstile-response"].ToString() : string.Empty;
        if (token.Length is 0 or > 2048)
        {
            return false;
        }

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["secret"] = options.SecretKey, ["response"] = token, ["remoteip"] = http.Connection.RemoteIpAddress?.ToString() ?? string.Empty,
            });
            using var response = await client.PostAsync(new Uri(Host + "/turnstile/v0/siteverify"), content, http.RequestAborted);
            var answer = await response.Content.ReadFromJsonAsync<Answer>(http.RequestAborted);
            // A token of another form of this site doesn't count here. Cloudflare's test keys send no action.
            return answer is { Success: true } && (string.IsNullOrEmpty(answer.Action) || answer.Action == action);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !http.RequestAborted.IsCancellationRequested)
        {
            LogUnreachable(logger, ex);
            return false; // closed when Cloudflare can't be asked
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Turnstile could not be asked")]
    private static partial void LogUnreachable(ILogger logger, Exception ex);

    private sealed record Answer([property: JsonPropertyName("success")] bool Success, [property: JsonPropertyName("action")] string? Action);
}

/// <summary>
/// Limits how often one address may send the sign-in and sign-up forms, and how fast it may read pages. Limits per email address are in
/// <see cref="SignUpService"/>, and five wrong passwords or codes lock an account (Identity).
/// </summary>
internal static class PortalRateLimits
{
    public static void AddPortalRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var signIn = configuration.GetValue("Portal:Limits:SignInPer5Minutes", 30);
        var reads = configuration.GetValue("Portal:Limits:ReadsPerMinute", 900);
        var signUp = configuration.GetValue("Portal:Limits:SignUpPerHour", 15);
        services.AddRateLimiter(o =>
        {
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            {
                var path = http.Request.Path;
                if (path.StartsWithSegments("/health") || path == UniversalPOS.Web.PageProblems.Path)
                {
                    return RateLimitPartition.GetNoLimiter("free");
                }

                // Generous: a page with its pictures and fonts is about 10 requests the first time, and an office shares one address.
                var from = Client(http.Connection.RemoteIpAddress);
                if (!HttpMethods.IsPost(http.Request.Method))
                {
                    return Window("read|" + from, reads, TimeSpan.FromMinutes(1));
                }

                return path.StartsWithSegments("/signup", StringComparison.OrdinalIgnoreCase) ? Window("up|" + from, signUp, TimeSpan.FromHours(1))
                    : path.StartsWithSegments("/login", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/link", StringComparison.OrdinalIgnoreCase)
                      || path.StartsWithSegments("/setup", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/welcome", StringComparison.OrdinalIgnoreCase)
                      || path.StartsWithSegments("/forgot", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/reset", StringComparison.OrdinalIgnoreCase) ? Window("in|" + from, signIn, TimeSpan.FromMinutes(5))
                    : Window("form|" + from, reads, TimeSpan.FromMinutes(1));
            });
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests; // PageProblems shows the page
            o.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((long)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                return ValueTask.CompletedTask;
            };
        });
    }

    private static RateLimitPartition<string> Window(string key, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window });

    /// <summary>One home or phone has a whole /64 of IPv6 addresses, so those count together.</summary>
    internal static string Client(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8))
            : address.ToString();
    }
}
