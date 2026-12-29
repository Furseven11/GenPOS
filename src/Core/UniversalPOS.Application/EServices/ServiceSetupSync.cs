using System.Globalization;
using System.Text.Json;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.EServices;

namespace UniversalPOS.Application.EServices;

/// <summary>The e-wallet setup as it travels between the portal, the server and the counters.</summary>
/// <param name="RowVersion">0 = from a counter that has not taken over the shared setup yet; it never replaces the shared one.</param>
public sealed record ServiceSetupPayload(Guid TenantId, ServiceSettings Settings, long RowVersion);

/// <summary>
/// One e-wallet setup for the whole business (docs/SPRINT-31.md). Until the owner saves it on the portal every counter keeps its own; from then on it is
/// one master record, whose id is the business's, and a change on a counter reaches the portal and the other counters too.
/// </summary>
public static class ServiceSetupSync
{
    /// <summary>The kind of the master record.</summary>
    public const string Kind = "service_settings";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The setup in a payload, or null when it holds none that can be read.</summary>
    internal static ServiceSettings? Read(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("settings", out var s) || s.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            return s.Deserialize<ServiceSettings>(Json) is { Wallets: not null, Providers: not null, Fees: not null } read ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static bool Same(ServiceSettings a, ServiceSettings b) => JsonSerializer.Serialize(a, Json) == JsonSerializer.Serialize(b, Json);

    internal static async Task<long> VersionAsync(IAppSettingsRepository settings, CancellationToken ct) =>
        long.TryParse(await settings.GetAsync(AppSettingKeys.ServiceSetupVersion, ct), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>The version of a change made on this device: the next one, or 0 while the setup is not shared.</summary>
    internal static async Task<long> NextVersionAsync(IAppSettingsRepository settings, CancellationToken ct)
    {
        var known = await VersionAsync(settings, ct);
        if (known == 0)
        {
            return 0;
        }

        await SetVersionAsync(settings, known + 1, ct);
        return known + 1;
    }

    internal static Task SetVersionAsync(IAppSettingsRepository settings, long version, CancellationToken ct) =>
        settings.SetAsync(AppSettingKeys.ServiceSetupVersion, version.ToString(CultureInfo.InvariantCulture), ct);
}
