namespace UniversalPOS.Cloud.Api.StoreOrders;

/// <summary>
/// Keeps the customers' address apart from everything else. On it only the ordering pages answer: no portal, no device API, no app updates; and the other addresses
/// don't know the ordering pages. The edge does the same (deployment/cloud/edge/Caddyfile); this holds also when that is set up wrongly.
/// </summary>
public static class OrderHosts
{
    public static IApplicationBuilder UseOrderHosts(this IApplicationBuilder app, OrderingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return app.Use((http, next) =>
        {
            var ordering = IsOrdering(http.Request.Path);
            var onOrderHost = options.Host.Length > 0 && string.Equals(http.Request.Host.Host, options.Host, StringComparison.OrdinalIgnoreCase);
            if (ordering == onOrderHost)
            {
                return next(http);
            }

            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        });
    }

    /// <summary>For the log: whoever has the secret of a link can open it, so it is not written down.</summary>
    internal static string Masked(string path)
    {
        var parts = path.Split('/');
        var secret = parts.Length > 2 && parts[1].ToLowerInvariant() is "s" or "o" ? 2
            : parts.Length > 4 && parts[1].ToLowerInvariant() == "api" && parts[2].ToLowerInvariant() == "m" ? 4 : 0;
        if (secret > 0 && secret < parts.Length)
        {
            parts[secret] = "…";
        }

        return string.Join('/', parts);
    }

    /// <summary>Capitals don't matter, as for the routes.</summary>
    internal static bool IsOrdering(PathString path) => !path.HasValue || path == "/"
        || path.StartsWithSegments("/s", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/o", StringComparison.OrdinalIgnoreCase)
        || path.StartsWithSegments("/a", StringComparison.OrdinalIgnoreCase);
}
