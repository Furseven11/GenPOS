using System.Text.Json;
using System.Text.Json.Serialization;

namespace UniversalPOS.Cloud.Api.StoreOrders;

public interface IOrderHumanCheck
{
    /// <summary>True only when Cloudflare says that a person sent this, on our page, for an order.</summary>
    Task<bool> PassedAsync(string? token, string? address, CancellationToken cancellationToken);
}

/// <summary>
/// Cloudflare Turnstile for orders (docs/SPRINT-48.md). Closed in every doubt: no keys, no answer, another page's token. Its public test keys always pass and name another
/// host, so they don't work here either.
/// </summary>
public sealed partial class OrderHumanCheck(HttpClient client, OrderingOptions options, ILogger<OrderHumanCheck> logger) : IOrderHumanCheck
{
    public const string Host = "https://challenges.cloudflare.com";
    public const string Action = "order";

    public async Task<bool> PassedAsync(string? token, string? address, CancellationToken cancellationToken)
    {
        if (!options.IsReady || token is not { Length: > 0 and <= 2048 })
        {
            return false;
        }

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["secret"] = options.Turnstile.SecretKey, ["response"] = token, ["remoteip"] = address ?? string.Empty,
            });
            using var response = await client.PostAsync(new Uri(Host + "/turnstile/v0/siteverify"), content, cancellationToken);
            return await response.Content.ReadFromJsonAsync<Answer>(cancellationToken) is { Success: true, Action: Action } answer
                && string.Equals(answer.Hostname, options.Host, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException
                                   || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogUnreachable(logger, ex);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Turnstile could not be asked for an order")]
    private static partial void LogUnreachable(ILogger logger, Exception ex);

    private sealed record Answer([property: JsonPropertyName("success")] bool Success, [property: JsonPropertyName("action")] string? Action,
        [property: JsonPropertyName("hostname")] string? Hostname);
}
