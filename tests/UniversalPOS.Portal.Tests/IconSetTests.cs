using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Shouldly;
using UniversalPOS.Admin.Portal;

namespace UniversalPOS.Portal.Tests;

/// <summary>The owner's icon set is complete and the same in the portals and the POS app (which has no tests of its own).</summary>
public sealed class IconSetTests
{
    private static readonly string Clients = Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "src", "Clients");
    private static readonly string App = Path.Combine(Clients, "UniversalPOS.App");
    private static readonly string[] Looks = [IconSet.Light, IconSet.Dark, IconSet.Tile];

    [Fact]
    public void Every_icon_has_its_three_drawings_and_they_are_the_same_in_the_app()
    {
        foreach (var file in IconSet.Names.SelectMany(n => Looks.Select(l => IconSet.File(n, l)!)))
        {
            var portal = File.ReadAllBytes(Path.Combine(Clients, "UniversalPOS.Admin", "wwwroot", file));
            File.ReadAllBytes(Path.Combine(App, "Resources", "Images", Path.GetFileName(file))).ShouldBe(portal, file);
        }
    }

    [Fact]
    public void The_app_names_only_icons_of_the_set()
    {
        var names = Regex.Matches(File.ReadAllText(Path.Combine(App, "Resources", "Styles", "Icons.cs")), "const string \\w+ = \"(\\w+)\"")
            .Select(m => m.Groups[1].Value).ToList();
        names.ShouldBe(IconSet.Names, ignoreOrder: true);
    }

    [Fact]
    public void Menu_places_use_the_set_except_where_it_has_no_drawing() =>
        PortalMenu.Pages.Concat(PortalMenu.Reports).Concat(PortalMenu.Actions).Where(i => !IconSet.Names.Contains(i.Icon)).Select(i => i.Icon)
            .Distinct().ShouldBe(["point_of_sale", "download", "computer"], ignoreOrder: true);

    private static string Here([CallerFilePath] string path = "") => path;
}
