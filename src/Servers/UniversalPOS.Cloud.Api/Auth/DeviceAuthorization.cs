using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Devices;

namespace UniversalPOS.Cloud.Api.Auth;

public static class RateLimitPolicies
{
    public const string Enrol = "enrol";
    public const string Token = "token";
    public const string Sync = "sync";
    public const string Open = "open";
    public const string Till = "till";
    public const string Menu = "menu";
}

public static class DeviceAuthorization
{
    public const string DevicePolicy = "device";

    /// <summary>JWT bearer for device tokens, the device policy, and rate limits for enrolment, tokens and sync.</summary>
    public static IServiceCollection AddDeviceAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(DeviceTokenOptions.Section).Get<DeviceTokenOptions>() ?? new DeviceTokenOptions();
        options.Validate();
        services.AddSingleton(options);

        var signingKey = new DeviceTokenSigningKey(configuration[$"{DeviceTokenOptions.Section}:SigningKeyPem"] ?? string.Empty);
        services.AddSingleton(signingKey);
        services.AddSingleton<UniversalPOS.Application.Abstractions.Devices.IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddSingleton<UniversalPOS.Application.Abstractions.Devices.ILicenceSigner, LicenceSigner>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = DeviceClaims.Issuer,
                    ValidAudience = DeviceClaims.Audience,
                    IssuerSigningKey = signingKey.Key,
                    ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                    ClockSkew = TimeSpan.FromSeconds(30),
                    RequireExpirationTime = true,
                    RequireSignedTokens = true,
                };
                o.Events = new JwtBearerEvents
                {
                    // A revoked device is refused at once, even while its last access token has not expired.
                    OnTokenValidated = async context =>
                    {
                        var device = context.Principal is null ? null : DeviceClaims.Read(context.Principal);
                        if (device is not null)
                        {
                            // From here on the database shows this request the device's own account only (Sprint 11).
                            context.HttpContext.RequestServices.GetRequiredService<ITenantScope>().Enter(device.Value.TenantId);
                        }

                        var revoke = context.HttpContext.RequestServices.GetRequiredService<RevokeDeviceHandler>();
                        if (device is null || !await revoke.IsActiveAsync(device.Value.DeviceId, context.HttpContext.RequestAborted))
                        {
                            context.Fail("device_revoked");
                        }
                    },
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(DevicePolicy, p => p.RequireAuthenticatedUser().RequireClaim(DeviceClaims.TokenKind, DeviceClaims.DeviceTokenKind));

        var limits = configuration.GetSection("RateLimits");
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(RateLimitPolicies.Enrol, ctx => PerIp(ctx, limits.GetValue("EnrolPerMinute", 10)));
            o.AddPolicy(RateLimitPolicies.Token, ctx => PerIp(ctx, limits.GetValue("TokenPerMinute", 60)));
            o.AddPolicy(RateLimitPolicies.Open, ctx => PerIp(ctx, limits.GetValue("OpenPerMinute", 300)));
            o.AddPolicy(RateLimitPolicies.Menu, ctx => PerIp(ctx, limits.GetValue("MenuPerMinute", 600))); // many customers can share one address
            o.AddPolicy(RateLimitPolicies.Till, ctx => RateLimitPartition.GetFixedWindowLimiter(DeviceClaims.Read(ctx.User)?.DeviceId.ToString() ?? "unknown",
                _ => Window(limits.GetValue("TillPerMinute", 1200))));
            o.AddPolicy(RateLimitPolicies.Sync, ctx =>
            {
                var device = DeviceClaims.Read(ctx.User);
                var key = device?.DeviceId.ToString() ?? ClientIp(ctx.Connection.RemoteIpAddress);
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => Window(limits.GetValue("SyncPerMinute", 300)));
            });
        });

        return services;
    }

    private static RateLimitPartition<string> PerIp(HttpContext ctx, int perMinute) =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientIp(ctx.Connection.RemoteIpAddress),
            _ => Window(perMinute));

    /// <summary>
    /// One home or phone is handed a whole /64 of IPv6 addresses, so count those together; otherwise a single
    /// line could slip every limit by changing address each request. Mirrors UniversalPOS.Admin.Portal HumanChecks.Client.
    /// </summary>
    internal static string ClientIp(System.Net.IPAddress? address)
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

    private static FixedWindowRateLimiterOptions Window(int perMinute) => new()
    {
        PermitLimit = Math.Max(1, perMinute),
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
    };
}
