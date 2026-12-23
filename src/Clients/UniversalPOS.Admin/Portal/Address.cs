using System.Globalization;

namespace UniversalPOS.Admin.Portal;

/// <summary>
/// Reads what an address says after its question mark. People change addresses by hand and old links get cut, so anything
/// unreadable counts as not given: the page opens with its usual choice instead of an error (docs/SPRINT-18.md).
/// </summary>
internal static class Address
{
    private const int LastPage = 100_000;

    public static Guid? Id(string? value) => Guid.TryParse(value, out var id) ? id : null;

    public static int Page(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var page) ? Math.Clamp(page, 1, LastPage) : 1;

    /// <summary>Typed search words without control characters, which the database refuses.</summary>
    public static string? Text(string? value) =>
        value is null ? null : string.Concat(value.Where(c => !char.IsControl(c)));
}
