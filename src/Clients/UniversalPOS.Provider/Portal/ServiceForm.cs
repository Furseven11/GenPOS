using System.Globalization;
using UniversalPOS.Application.Abstractions.Provider;
using UniversalPOS.Application.Provider;

namespace UniversalPOS.Provider.Portal;

/// <summary>Plan, end date and limits as typed on a form.</summary>
internal static class ServiceForm
{
    /// <param name="current">The client as it is now: an unchanged date keeps its time of day.</param>
    public static ProviderService Read(IFormCollection form, ProviderClient? current)
    {
        var typed = form["ends"].ToString();
        var ends = typed.Length == 0 ? null
            : typed == Say.DateField(current?.EndsAt) ? current!.EndsAt
            : Say.EndOf(typed) ?? throw new ProviderException("Give the end date as a date.");
        return new(form["plan"].ToString(), ends, Number(form["stores"].ToString()), Number(form["devices"].ToString()));
    }

    private static int? Number(string text) => text.Length == 0 ? null
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n
        : throw new ProviderException("Stores and devices must be numbers.");
}

internal static class OwnerLinks
{
    public static string? For(IConfiguration configuration, string? code) => code is null ? null
        : new Uri(new Uri(configuration["Provider:OwnerPortalUrl"] is { Length: > 0 } url ? url : "https://pos.fourseventechnology.com/"), "welcome?code=" + code).ToString();
}
