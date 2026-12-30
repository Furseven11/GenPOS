using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Sync;

namespace UniversalPOS.Admin.Portal;

/// <summary>Whether a device is online, in one word and colour, the same on every page.</summary>
public static class DeviceState
{
    public static string Kind(PortalDevice d, DateTimeOffset now) => d.IsMoved || d.IsReset ? "neutral"
        : d.IsBlocked ? "error"
        : IsOnline(d, now) ? "success"
        : "neutral";

    public static string Text(PortalDevice d, DateTimeOffset now) => d.IsMoved ? "Moved"
        : d.IsReset ? "Reset"
        : d.IsBlocked ? "Blocked"
        : d.LastSyncAt is null ? "Never synced"
        : IsOnline(d, now) ? "Online"
        : "Offline";

    public static string Icon(PortalDevice d) => d.Platform == nameof(Domain.Devices.DevicePlatform.Windows) ? "computer" : "point_of_sale";

    /// <summary>Heard from in the last 5 minutes. An open app syncs every 2 minutes, also with nothing new to send, so one missed sync doesn't count.</summary>
    public static bool IsOnline(PortalDevice d, DateTimeOffset now) => !d.IsBlocked && now - d.LastSyncAt <= StockFreshnessHandler.TillSilent;

    /// <summary>"2 of 3 online"; blocked devices don't count.</summary>
    public static string Count(IEnumerable<PortalDevice> devices, DateTimeOffset now)
    {
        var own = devices.Where(d => !d.IsBlocked).ToList();
        return $"{own.Count(d => IsOnline(d, now))} of {own.Count} online";
    }
}
