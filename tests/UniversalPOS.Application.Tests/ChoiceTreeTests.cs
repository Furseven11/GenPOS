using UniversalPOS.Application.Catalog;

namespace UniversalPOS.Application.Tests;

/// <summary>The list to choose a category or brand from: search, and groups that open and close (docs/SPRINT-46.md).</summary>
public sealed class ChoiceTreeTests
{
    private static readonly (Guid Id, string Path)[] All = [.. new[]
    {
        "Alcoholic drinks", "Animal feeds", "Animal feeds › Dog and cat food", "Animal feeds › Hog feeds", "Animal feeds › Hog feeds › Starter", "Beverages", "Off › Left over",
    }.Select(p => (Guid.NewGuid(), p))];

    private static Guid Id(string path) => All.Single(c => c.Path == path).Id;

    private static string[] Show(string? search, params string[] turned) =>
        [.. ChoiceTree.Show(All, search, turned.Select(Id).ToHashSet()).Select(l => new string('-', l.Depth) + l.Name + (l.IsGroup ? l.IsOpen ? " (open)" : " (closed)" : string.Empty))];

    [Fact]
    public void Sub_categories_show_once_their_category_is_opened()
    {
        Show(null).ShouldBe(["Alcoholic drinks", "Animal feeds (closed)", "Beverages", "Off › Left over"]);
        Show(" ", "Animal feeds").ShouldBe(["Alcoholic drinks", "Animal feeds (open)", "-Just Animal feeds", "-Dog and cat food", "-Hog feeds (closed)", "Beverages", "Off › Left over"]);
        var self = ChoiceTree.Show(All, null, new HashSet<Guid> { Id("Animal feeds") }).Single(l => l.IsSelf);
        self.Id.ShouldBe(Id("Animal feeds"));
    }

    [Fact]
    public void A_search_opens_what_it_finds_and_a_tap_closes_it()
    {
        Show("DOG").ShouldBe(["Animal feeds (open)", "-Dog and cat food"]);
        Show("start hog").ShouldBe(["Animal feeds (open)", "-Hog feeds (open)", "--Starter"]);
        Show("animal").ShouldBe(["Animal feeds (open)", "-Just Animal feeds", "-Dog and cat food", "-Hog feeds (open)", "--Just Hog feeds", "--Starter"]);
        Show("dog", "Animal feeds").ShouldBe(["Animal feeds (closed)"]);
        Show("xyz").ShouldBeEmpty();
    }

    [Fact]
    public void What_is_chosen_is_in_sight_at_first()
    {
        ChoiceTree.OpenFor(All, Id("Animal feeds › Hog feeds › Starter")).ShouldBe([Id("Animal feeds › Hog feeds"), Id("Animal feeds")], ignoreOrder: true);
        ChoiceTree.OpenFor(All, Id("Animal feeds")).ShouldBe([Id("Animal feeds")]);
        ChoiceTree.OpenFor(All, Id("Beverages")).ShouldBeEmpty();
        ChoiceTree.OpenFor(All, null).ShouldBeEmpty();
    }
}
