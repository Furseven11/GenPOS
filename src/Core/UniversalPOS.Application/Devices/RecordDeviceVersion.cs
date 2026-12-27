using System.Text.RegularExpressions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.Application.Devices;

/// <summary>
/// Server side: keeps when a device last synced and the app version it reports, so the portal shows a device that has nothing
/// new to send as connected, with the version it runs now. Display only; never used for access. Unknown text is ignored.
/// </summary>
public sealed partial class RecordDeviceVersionHandler(ICloudDeviceStore store, IClock clock)
{
    /// <summary>Devices sync every 2 minutes; contacts closer together than this are not written again.</summary>
    public static readonly TimeSpan Step = TimeSpan.FromMinutes(1);

    public async Task HandleAsync(Guid deviceId, string? appVersion, CancellationToken cancellationToken = default)
    {
        var version = appVersion is not null && VersionText().IsMatch(appVersion) ? appVersion : null;
        await store.ExecuteAsync(async ct =>
        {
            if (await store.GetDeviceAsync(deviceId, ct) is { } device
                && ((version is not null && device.AppVersion != version) || clock.UtcNow - device.LastSeenAt >= Step))
            {
                device.RecordSeen(version ?? device.AppVersion, clock.UtcNow);
            }
        }, cancellationToken);
    }

    [GeneratedRegex(@"^\d{1,5}(\.\d{1,5}){1,3}$")]
    private static partial Regex VersionText();
}
