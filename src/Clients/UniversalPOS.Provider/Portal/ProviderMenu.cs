using UniversalPOS.Application.Abstractions.Provider;
using UniversalPOS.Application.Provider;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Provider.Portal;

public sealed record ProviderMenuItem(string Group, string Name, string Href, string Icon);

public static class ProviderMenu
{
    public static readonly IReadOnlyList<ProviderMenuItem> Pages =
    [
        new("Clients", "Overview", "", "dashboard"),
        new("Clients", "Clients", "clients", "group"),
        new("Clients", "Devices", "devices", "point_of_sale"),
        new("Service", "Plans", "plans", "payments"),
        new("Service", "Activity log", "activity", "history"),
    ];

    public static ProviderMenuItem? For(string relativePath)
    {
        var first = relativePath.Split('?', '#')[0].Trim('/').Split('/')[0].ToLowerInvariant();
        return Pages.FirstOrDefault(p => p.Href == first);
    }
}

/// <summary>Words and colours for a client's state, a device and a log line, the same on every page.</summary>
public static class Say
{
    public static readonly TimeZoneInfo Manila = TimeZoneInfo.CreateCustomTimeZone("PH", TimeSpan.FromHours(8), "Philippine time", "Philippine time");
    private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    private static readonly TimeSpan Quiet = Application.Portal.PortalDashboardHandler.QuietDevice;

    public static (string Kind, string Text) State(ProviderClient c, DateTimeOffset now) => ProviderClientsHandler.StateOf(c, now) switch
    {
        ClientState.Suspended => ("error", "Suspended"),
        ClientState.Waiting => ("neutral", c.HasOwner ? "Waiting for first device" : "Waiting for the owner"),
        ClientState.Ended => ("error", c.IsTrial ? "Trial over" : "Ended, no new sales"),
        ClientState.Grace => ("error", "Grace days"),
        ClientState.EndingSoon => ("warning", $"{(c.IsTrial ? "Trial ends" : "Ends")} in {Days(c.EndsAt!.Value - now)}"),
        ClientState.Trial => ("success", "Trial"),
        _ => ("success", "Active"),
    };

    public static (string Kind, string Text) Device(ProviderDevice d, DateTimeOffset now) => d.Blocked ? ("error", "Blocked")
        : d.Parked > 0 ? ("error", "Records set aside")
        : d.LastUploadAt is not { } last ? ("neutral", "Never uploaded")
        : now - last > Quiet ? ("warning", "Not uploading")
        : ("success", "Uploading");

    /// <summary>When the service ends, or why it has no date.</summary>
    public static string Ends(ProviderClient c) => c.EndsAt is { } e ? Date(e)
        : c.StartedAt is null && c.PlanDays is { } days ? $"{days} days from first device" : "No end date";

    public static string Date(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Manila).ToString("MMM d, yyyy", Inv);

    /// <summary>For a date field; <see cref="EndOf"/> reads it back as the last minute of that day.</summary>
    public static string DateField(DateTimeOffset? at) => at is { } a ? TimeZoneInfo.ConvertTime(a, Manila).ToString("yyyy-MM-dd", Inv) : string.Empty;

    public static DateTimeOffset? EndOf(string? date) => DateOnly.TryParseExact(date, "yyyy-MM-dd", Inv, System.Globalization.DateTimeStyles.None, out var d) && d.Year is > 2020 and < 2200
        ? new DateTimeOffset(d.ToDateTime(new TimeOnly(23, 59, 59)), Manila.BaseUtcOffset) : null;

    public static string Of(int have, int? limit) => limit is { } l ? $"{have} of {l}" : $"{have}, no limit";

    public static string Days(TimeSpan left) => Math.Max(1, (int)Math.Ceiling(left.TotalDays)) is var d && d == 1 ? "1 day" : $"{d} days";

    public static string Action(string action) => action switch
    {
        "provider.client_added" => "Client added",
        "provider.notes_changed" => "Contact details changed",
        "provider.service_changed" => "Plan or limits changed",
        "provider.extended" => "Extended",
        "provider.suspended" => "Suspended",
        "provider.resumed" => "Resumed",
        "provider.modules_changed" => "Modules changed",
        "provider.device_blocked" => "Device blocked",
        "provider.owner_invited" => "Sign-in link for the owner",
        "provider.owner_reset" => "Owner's sign-in reset",
        "provider.records_requested" => "Asked to see their records",
        "provider.records_viewed" => "Looked at their records",
        "provider.records_closed" => "Records closed",
        "provider.signed_in" => "Signed in",
        "provider.sign_in_failed" => "Sign-in failed",
        "provider.code_failed" => "Wrong authenticator code",
        "provider.locked_out" => "Locked for 15 minutes",
        "provider.setup_finished" => "Sign-in set up",
        "provider.user_created" => "Provider sign-in made on the server",
        "provider.user_reset" => "Provider sign-in reset on the server",
        "provider.user_disabled" => "Provider sign-in switched off on the server",
        _ => action,
    };

    /// <summary>The line without the client number in front.</summary>
    public static string Detail(string detail) => detail.Split(' ', 2) is [_, var rest] ? rest : detail;

    public static string ModuleIcon(string module) => module switch
    {
        PlanFeatures.Store => "shopping_basket",
        PlanFeatures.Food => "restaurant",
        PlanFeatures.FastFood => "lunch_dining",
        PlanFeatures.Gadgets => "computer",
        PlanFeatures.EServices => "smartphone",
        PlanFeatures.Credit => "group",
        PlanFeatures.Suppliers => "local_shipping",
        PlanFeatures.Recipes => "list_alt",
        PlanFeatures.Import => "download",
        _ => "storefront",
    };
}
