using System.Globalization;

namespace UniversalPOS.Application.Catalog;

/// <summary>One line of the list to choose a category or a brand from.</summary>
/// <param name="Depth">0 = not inside another.</param>
/// <param name="IsGroup">Has others inside: a tap opens or closes it.</param>
/// <param name="IsSelf">The first line inside an open group: chooses the group itself.</param>
public sealed record ChoiceLine(Guid Id, string Name, int Depth, bool IsGroup = false, bool IsOpen = false, bool IsSelf = false);

/// <summary>
/// What a long list of categories or brands shows (docs/SPRINT-46.md): what is inside another is hidden until that one is opened, and a search shows
/// whatever fits together with where it is. The owner portal does the same in js/group-pick.js.
/// </summary>
public static class ChoiceTree
{
    /// <summary>Between the names of a path: "Animal feeds › Hog feeds".</summary>
    public const string Separator = " › ";

    private sealed record Node(Guid Id, string Path, string Name, Node? Under)
    {
        public List<Node> Inside { get; } = [];
    }

    /// <param name="all">Every choice with its path, in the order to show.</param>
    /// <param name="turned">Groups the user tapped: opened while there is no search, closed while there is one (a search opens all it shows).</param>
    public static IReadOnlyList<ChoiceLine> Show(IEnumerable<(Guid Id, string Path)> all, string? search, IReadOnlySet<Guid> turned)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(turned);
        var words = (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var lines = new List<ChoiceLine>();
        foreach (var top in Build(all).Where(n => n.Under is null))
        {
            Add(top, 0);
        }

        return lines;

        bool Shown(Node n) => Fits(n.Path, words) || n.Inside.Any(Shown);

        void Add(Node n, int depth)
        {
            if (!Shown(n))
            {
                return;
            }

            var inside = n.Inside.Where(Shown).ToList();
            if (inside.Count == 0)
            {
                lines.Add(new ChoiceLine(n.Id, n.Name, depth));
                return;
            }

            var open = turned.Contains(n.Id) != words.Length > 0;
            lines.Add(new ChoiceLine(n.Id, n.Name, depth, IsGroup: true, IsOpen: open));
            if (!open)
            {
                return;
            }

            if (Fits(n.Path, words))
            {
                lines.Add(new ChoiceLine(n.Id, $"Just {n.Name}", depth + 1, IsSelf: true));
            }

            foreach (var one in inside)
            {
                Add(one, depth + 1);
            }
        }
    }

    /// <summary>The groups to open at first, so that what is chosen now is in sight.</summary>
    public static HashSet<Guid> OpenFor(IEnumerable<(Guid Id, string Path)> all, Guid? chosen)
    {
        ArgumentNullException.ThrowIfNull(all);
        var open = new HashSet<Guid>();
        var at = Build(all).FirstOrDefault(n => n.Id == chosen);
        for (at = at?.Inside.Count > 0 ? at : at?.Under; at is not null; at = at.Under)
        {
            open.Add(at.Id);
        }

        return open;
    }

    /// <summary>One whose upper category isn't on the list stands on its own with its whole path.</summary>
    private static List<Node> Build(IEnumerable<(Guid Id, string Path)> all)
    {
        var list = all.ToList();
        var ids = new Dictionary<string, Guid>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var (id, path) in list)
        {
            ids.TryAdd(path, id);
        }

        var made = new Dictionary<Guid, Node>();
        var paths = list.DistinctBy(c => c.Id).ToDictionary(c => c.Id, c => c.Path);
        foreach (var id in paths.Keys)
        {
            Make(id);
        }

        return [.. paths.Keys.Select(id => made[id])];

        Node Make(Guid id)
        {
            if (made.TryGetValue(id, out var known))
            {
                return known;
            }

            var path = paths[id];
            var cut = path.LastIndexOf(Separator, StringComparison.Ordinal);
            var under = cut > 0 && ids.TryGetValue(path[..cut], out var above) ? Make(above) : null;
            made[id] = known = new Node(id, path, under is null ? path : path[(cut + Separator.Length)..], under);
            under?.Inside.Add(known);
            return known;
        }
    }

    /// <summary>Every word is somewhere in the path, so "feeds dog" finds Animal feeds › Dog and cat food.</summary>
    private static bool Fits(string path, string[] words) =>
        words.All(w => CultureInfo.CurrentCulture.CompareInfo.IndexOf(path, w, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
}
