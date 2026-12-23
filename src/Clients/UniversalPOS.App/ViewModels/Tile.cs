namespace UniversalPOS.App.ViewModels;

/// <summary>A tile that opens a screen.</summary>
/// <param name="IsMain">The one people use all day (selling); it stands out.</param>
public sealed record Tile(string Icon, string Title, string Detail, string Route, IDictionary<string, object>? Parameters = null, bool IsMain = false);

/// <summary>Tiles under one heading; <see cref="From"/> leaves out empty groups.</summary>
public sealed record TileSection(string Title, IReadOnlyList<Tile> Tiles)
{
    /// <summary>The sections that have a tile the user may open (null tiles are left out).</summary>
    public static IReadOnlyList<TileSection> From(params (string Title, Tile?[] Tiles)[] sections) =>
        [.. sections.Select(s => new TileSection(s.Title, [.. s.Tiles.OfType<Tile>()])).Where(s => s.Tiles.Count > 0)];
}
