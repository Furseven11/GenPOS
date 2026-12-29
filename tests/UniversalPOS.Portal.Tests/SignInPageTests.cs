using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Admin.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>The sign-in page's logo, strengths and portfolio link (docs/SPRINT-26.md).</summary>
[Collection(PortalCollection.Name)]
public sealed partial class SignInPageTests(PortalFactory factory)
{
    [Fact]
    public async Task Moving_logo_has_exactly_the_shapes_of_the_owners_logo_file()
    {
        var client = factory.CreateClient();
        var page = await client.GetStringAsync("/login");
        var live = Regex.Match(page, "<svg class=\"logo-live\".*?</svg>", RegexOptions.Singleline).Value;
        Shapes(live).ShouldBe(Shapes(await client.GetStringAsync("/favicon.svg")));
    }

    [Fact]
    public async Task Portfolio_link_opens_apart_and_can_be_changed_to_https_only()
    {
        var page = await factory.CreateClient().GetStringAsync("/login");
        page.ShouldContain("href=\"https://fourseventechnology.com/portfolio/\" target=\"_blank\" rel=\"noopener\"");
        page.ShouldNotContain("style=\""); // the Content-Security-Policy would block it
        Url("https://example.com/work").ShouldBe("https://example.com/work");
        Url("javascript:alert(1)").ShouldBe("https://fourseventechnology.com/portfolio/");
        Url("").ShouldBe("https://fourseventechnology.com/portfolio/");
    }

    [Fact]
    public async Task Says_what_the_pos_is_good_at_and_keeps_the_sample_screens_from_screen_readers()
    {
        var page = System.Net.WebUtility.HtmlDecode(await factory.CreateClient().GetStringAsync("/login"));
        foreach (var (_, title, text) in SignInMessages.Strengths)
        {
            page.ShouldContain($"<strong>{title}</strong><span>{text}</span>");
        }

        page.ShouldContain("<div class=\"gate-back\" aria-hidden=\"true\">");
        page.ShouldContain("css/sign-in");
    }

    private static string Url(string value) => SignInMessages.PortfolioUrl(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Portal:PortfolioUrl"] = value }).Build());

    /// <summary>Every shape and placing, without our part names; the parts are drawn in another order, which no overlap shows.</summary>
    private static List<string> Shapes(string svg) => Shape().Matches(svg)
        .Select(m => Regex.Replace(m.Value, " class=\"[^\"]*\"", string.Empty).Replace("/>", ">", StringComparison.Ordinal).Trim()).Where(s => s != "<g>").Order(StringComparer.Ordinal).ToList();

    [GeneratedRegex("<(g|path|rect|circle)[^>]*>")]
    private static partial Regex Shape();
}
