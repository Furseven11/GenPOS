using System.Text.RegularExpressions;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;

namespace UniversalPOS.Application.Devices;

/// <summary>
/// Server side: keeps the app version a device reports with its uploads, so the portal shows the version it runs now
/// and not the one it had when it was linked. Display only; never used for access. Unknown text is ignored.
/// </summary>
public sealed partial class RecordDeviceVersionHandler(ICloudDeviceStore store, IClock clock)
{
    public async Task HandleAsync(Guid deviceId, string? appVersion, CancellationToken cancellationToken = default)
    {
        if (appVersion is null || !VersionText().IsMatch(appVersion))
        {
            return;
        }

        await store.ExecuteAsync(async ct =>
        {
            if (await store.GetDeviceAsync(deviceId, ct) is { } device && device.AppVersion != appVersion)
            {
                device.RecordSeen(appVersion, clock.UtcNow);
            }
        }, cancellationToken);
    }

    [GeneratedRegex(@"^\d{1,5}(\.\d{1,5}){1,3}$")]
    private static partial Regex VersionText();
}
