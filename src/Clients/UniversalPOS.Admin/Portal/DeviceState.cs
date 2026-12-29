using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.Admin.Portal;

/// <summary>How a device is doing, in one word and colour, the same on every page.</summary>
public static class DeviceState
{
    public static string Kind(PortalDevice d, DateTimeOffset now) => d.IsBlocked || d.Parked > 0 ? "error"
        : d.LastUploadAt is null ? "neutral"
        : Quiet(d, now) ? "warning"
        : IsOnline(d, now) ? "success"
        : "neutral"; // closed for the night: nothing to act on yet

    public static string Text(PortalDevice d, DateTimeOffset now) => d.IsBlocked ? "Blocked"
        : d.Parked > 0 ? "Records set aside"
        : d.LastUploadAt is null ? "Never uploaded"
        : Quiet(d, now) ? "Not syncing"
        : IsOnline(d, now) ? "Online"
        : "Offline";

    public static string Icon(PortalDevice d) => d.Platform == nameof(Domain.Devices.DevicePlatform.Windows) ? "computer" : "point_of_sale";

    /// <summary>Heard from in the last minutes. An open app syncs every 2 minutes, also with nothing new to send.</summary>
    public static bool IsOnline(PortalDevice d, DateTimeOffset now) => now - d.LastSyncAt <= StockFreshnessHandler.TillSilent;

    private static bool Quiet(PortalDevice d, DateTimeOffset now) => now - d.LastSyncAt > PortalDashboardHandler.QuietDevice;
}
