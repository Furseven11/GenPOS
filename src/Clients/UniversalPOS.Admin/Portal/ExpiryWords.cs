using UniversalPOS.Application.Portal;

namespace UniversalPOS.Admin.Portal;

/// <summary>Expiration dates in words; the same as on the counters (docs/SPRINT-51.md).</summary>
public static class ExpiryWords
{
    public static string Status(PortalExpiryRow row, int warnDays)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.DaysLeft switch
        {
            < 0 => "Expired",
            0 => "Last day today",
            1 => "1 day left",
            var days when days <= warnDays => $"{days} days left",
            _ => "Good",
        };
    }

    public static string Kind(PortalExpiryRow row, int warnDays)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.IsExpired ? "error" : row.DaysLeft <= warnDays ? "warning" : "success";
    }

    public static string Expires(PortalExpiryRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return (row.IsExpired ? "Expired " : "Expires ") + Fmt.Day(row.Item.ExpiresOn);
    }
}
