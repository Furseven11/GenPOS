using System.Globalization;
using System.Reflection;

namespace UniversalPOS.Admin.Portal;

/// <summary>
/// Which version of the portal runs, for the bottom of the menu. install.sh hands over the date and the code it prints as
/// "Version:", so the owner can compare the two ("2026-12-28 9d1fb2f"). A build without it goes by the code in the program file.
/// </summary>
public static class PortalVersion
{
    public const string Setting = "TM_VERSION";

    public static string Text(string? installed)
    {
        var parts = (installed ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return $"{day.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)} · {parts[1]}";
        }

        var built = typeof(PortalVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+');
        return built is { Length: 2 } && built[1].Length >= 7 ? built[1][..7] : "not known";
    }
}
