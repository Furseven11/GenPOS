using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace UniversalPOS.Cloud.Api;

/// <summary>
/// Step 4: behind the POS's own edge proxy (tm-edge, reached only through the Cloudflare Tunnel), the real client address
/// and https come in X-Forwarded-For / X-Forwarded-Proto. Only the addresses in <c>Proxy:Trusted</c> (the edge's fixed
/// address on the private network) are believed; anything else, such as a LAN client on the direct port, is ignored.
/// </summary>
internal static class ProxyHeaders
{
    public static void AddTrustedProxyHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        var trusted = (configuration["Proxy:Trusted"] ?? string.Empty)
            .Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();
            o.ForwardLimit = 1;
            if (trusted.Length == 0)
            {
                o.ForwardedHeaders = ForwardedHeaders.None;
                return;
            }

            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var t in trusted)
            {
                if (t.Contains('/', StringComparison.Ordinal))
                {
                    o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(t));
                }
                else
                {
                    o.KnownProxies.Add(IPAddress.Parse(t));
                }
            }
        });
    }
}
