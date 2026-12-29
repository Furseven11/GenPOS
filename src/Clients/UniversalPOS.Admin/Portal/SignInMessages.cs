namespace UniversalPOS.Admin.Portal;

/// <summary>
/// What the sign-in page says about TindahanMate under the card, and the link to our portfolio. Change the words here. Say only what the live
/// version can do.
/// </summary>
public static class SignInMessages
{
    /// <summary>An icon of <see cref="IconSet"/>, a name of a few words (phones show only that) and one line.</summary>
    public static readonly IReadOnlyList<(string Icon, string Title, string Text)> Strengths =
    [
        ("offline", "Works offline", "Keep selling without internet. It uploads when you are back online."),
        ("sell", "One POS, many businesses", "Store, carinderia, café, gadgets, load and bills."),
        ("reports", "Management portal", "See and manage every branch from any browser."),
        ("stock", "Stock under control", "Deliveries, transfers and low-stock levels."),
    ];

    private const string Portfolio = "https://fourseventechnology.com/portfolio/";

    /// <summary>Where "See our portfolio" goes; <c>Portal:PortfolioUrl</c> changes it without a new version. Only https addresses.</summary>
    public static string PortfolioUrl(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Uri.TryCreate(configuration["Portal:PortfolioUrl"], UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? url.AbsoluteUri : Portfolio;
    }
}
