namespace UniversalPOS.Admin.Portal;

/// <summary>
/// What the navy half of the sign-in page says: three messages about TindahanMate that take turns, and the advert for
/// Fourseventechnology.com. Change the words here. Say only what the live version can do.
/// </summary>
public static class SignInMessages
{
    public static readonly IReadOnlyList<(string Title, string Text)> Lines =
    [
        ("See every branch from one place.", "Sales, stock, staff and counters, as your counters upload them."),
        ("Know your profit, not only your sales.", "Income, cost and expenses by business, branch and counter."),
        ("Receive a delivery without going to the store.", "Add products and stock here. Your counters get them on their next sync."),
    ];

    public const string AdTitle = "Need a website or a system for your business?";

    public const string AdText = "Fourseventechnology.com, the maker of TindahanMate, builds websites, business software and networks.";

    private const string Portfolio = "https://fourseventechnology.com/portfolio/";

    /// <summary>Where "See our portfolio" goes; <c>Portal:PortfolioUrl</c> changes it without a new version. Only https addresses.</summary>
    public static string PortfolioUrl(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Uri.TryCreate(configuration["Portal:PortfolioUrl"], UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? url.AbsoluteUri : Portfolio;
    }
}
