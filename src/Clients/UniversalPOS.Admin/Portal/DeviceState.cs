using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>How a device is doing, in one word and colour, the same on every page.</summary>
public static class DeviceState
{
    public static string Kind(PortalDevice d, DateTimeOffset now) => d.IsBlocked || d.Parked > 0 ? "error"
        : d.LastUploadAt is null ? "neutral"
        : Quiet(d, now) ? "warning"
        : "success";

    public static string Text(PortalDevice d, DateTimeOffset now) => d.IsBlocked ? "Blocked"
        : d.Parked > 0 ? "Records set aside"
        : d.LastUploadAt is null ? "Never uploaded"
        : Quiet(d, now) ? "Not uploading"
        : "Uploading";

    public static string Icon(PortalDevice d) => d.Platform == nameof(Domain.Devices.DevicePlatform.Windows) ? "computer" : "point_of_sale";

    private static bool Quiet(PortalDevice d, DateTimeOffset now) => now - d.LastUploadAt > PortalDashboardHandler.QuietDevice;
}
