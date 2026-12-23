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
        new("Clients", "Problems", "problems", "warning"),
        new("Service", "Features", "features", "toggle_on"),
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

    /// <summary>The letter in a client's round mark.</summary>
    public static string Initial(string name) => name.FirstOrDefault(char.IsLetterOrDigit) is var c && c != default ? char.ToUpperInvariant(c).ToString() : "?";

    public static string Date(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, Manila).ToString("MMM d, yyyy", Inv);

    /// <summary>For a date field; <see cref="EndOf"/> reads it back as the last minute of that day.</summary>
    public static string DateField(DateTimeOffset? at) => at is { } a ? TimeZoneInfo.ConvertTime(a, Manila).ToString("yyyy-MM-dd", Inv) : string.Empty;

    public static DateTimeOffset? EndOf(string? date) => DateOnly.TryParseExact(date, "yyyy-MM-dd", Inv, System.Globalization.DateTimeStyles.None, out var d) && d.Year is > 2020 and < 2200
        ? new DateTimeOffset(d.ToDateTime(new TimeOnly(23, 59, 59)), Manila.BaseUtcOffset) : null;

    /// <summary>"Today", "Yesterday", "41 days ago": days on the calendar in the Philippines.</summary>
    public static string Ago(DateTimeOffset? at, DateTimeOffset now) => at is not { } a ? "Never"
        : (TimeZoneInfo.ConvertTime(now, Manila).Date - TimeZoneInfo.ConvertTime(a, Manila).Date).Days switch
        {
            <= 0 => "Today",
            1 => "Yesterday",
            var d => $"{d} days ago",
        };

    public static (string Kind, string Icon, string Title, string Text) Problem(ProviderProblem p) => p.Kind switch
    {
        "upload" => ("error", "report", p.Count == 1 ? "1 upload was set aside" : $"{p.Count} uploads were set aside", p.Reason switch
        {
            "unreadable" => "The server could not read what was sent.",
            "refused" => "The database refused what was sent.",
            "wrong_owner" => "It names another store or device than the one that sent it.",
            "no_owner" => "It came without a store.",
            _ => "Something is missing in it.",
        } + $" Kind of record: {p.What}."),
        "portal" => ("error", "error", "A page of the owner portal failed" + Times(p.Count), $"{p.What}, {p.Reason}"),
        "cloud" => ("error", "error", "A request from a device failed" + Times(p.Count), $"{p.What}, {p.Reason}"),
        "app" => ("error", "error", "The app on a device had an error" + Times(p.Count), $"{p.What}, {p.Reason}"),
        "email" => ("warning", "mail", "A sign-in link could not be emailed", $"To {p.What}. Check the server's mailbox."),
        "locked" => ("warning", "lock", "An owner is locked out for some minutes", $"{p.What} typed a wrong password or code too often."),
        _ => ("warning", "cloud_off", "A device stopped uploading", p.What),
    };

    private static string Times(int count) => count == 1 ? string.Empty : $" {count} times";

    public static string ActionIcon(string action) => action switch
    {
        "provider.client_added" => "person_add",
        "provider.notes_changed" => "edit",
        "provider.service_changed" => "payments",
        "provider.extended" => "event",
        "provider.suspended" or "provider.device_blocked" or "provider.user_disabled" => "block",
        "provider.resumed" => "check_circle",
        "provider.modules_changed" or "provider.feature_started" => "toggle_on",
        "provider.feature_stopped" => "toggle_off",
        "provider.owner_invited" or "provider.owner_reset" or "provider.user_created" or "provider.user_reset" => "key",
        "provider.records_requested" or "provider.records_viewed" or "provider.records_closed" => "visibility",
        "provider.sign_in_failed" or "provider.code_failed" or "provider.locked_out" => "warning",
        _ => "lock",
    };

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
        "provider.feature_stopped" => "Feature switched off for everyone",
        "provider.feature_started" => "Feature switched on again",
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
