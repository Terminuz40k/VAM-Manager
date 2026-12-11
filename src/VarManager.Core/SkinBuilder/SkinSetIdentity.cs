using System.Text.RegularExpressions;
using VarManager.Core.SkinPresets;

namespace VarManager.Core.SkinBuilder;

/// <summary>
/// What makes a texture set "the same set" for an attached slider profile (T13-4): one of its maps, then its label.
/// </summary>
/// <param name="Map">The map the set is known by: its file name when that carries a content hash, else its full path.</param>
/// <param name="Source">The set's label, "Convert · demo"; empty when it has no name of its own.</param>
/// <remarks>
/// The tools end every map's name with a hash of its content, so the file name is the map, wherever it lies: the
/// same run sent again, from the history or from its job folder, gives the same name. The torso diffuse comes first
/// because it is the skin itself: the face may be swapped for a make-up face. A name without a hash says nothing
/// ("torso.png"), so such a map counts by its full path. When no attachment knows the map, the label decides: the
/// same set made again with other settings has new maps but its old name.
/// </remarks>
public sealed partial record SkinSetIdentity(string Map, string Source)
{
    private static readonly SkinRegion[] RegionOrder = [SkinRegion.Torso, SkinRegion.Limbs, SkinRegion.Face, SkinRegion.Genitals];

    /// <summary>The set a send holds; null when it has no map that fills a slot.</summary>
    public static SkinSetIdentity? Of(SkinTrayGroup group) =>
        First((region, map) => SkinGrid.Best(group, region, map, _ => false)) is { } item
            ? new(Key(item.Path), group.Source.Length > 0 ? SkinGrid.SourceLabel(group) : "") : null;

    /// <summary>The set whose maps are in the grid; null when the grid is empty.</summary>
    public static SkinSetIdentity? Of(SkinGrid grid) =>
        First((region, map) => grid[region, map]) is { } entry
            ? new(Key(entry.Path), entry.Source.Contains(SkinGrid.SourceSeparator, StringComparison.Ordinal) ? entry.Source : "") : null;

    /// <summary>
    /// The set whose maps are in the grid, when the send just put in the map that set is known by; null otherwise.
    /// A make-up face added to a skin doesn't make it another set.
    /// </summary>
    public static SkinSetIdentity? Of(SkinGrid grid, SkinTrayGroup filledFrom) =>
        Of(grid) is { } set && filledFrom.Items.Any(i => string.Equals(Key(i.Path), set.Map, StringComparison.OrdinalIgnoreCase)) ? set : null;

    /// <summary>A short name for the user: "Convert · demo", or the map's file name.</summary>
    public string Label => Source.Length > 0 ? Source : Path.GetFileName(Map);

    /// <summary>The diffuse maps first, then the others in the grid's order.</summary>
    private static T? First<T>(Func<SkinRegion, SkinMap, T?> find) where T : class =>
        SkinGrid.Maps.SelectMany(map => RegionOrder.Select(region => find(region, map))).FirstOrDefault(found => found is not null);

    private static string Key(string path) => ContentHash().IsMatch(Path.GetFileNameWithoutExtension(path)) ? Path.GetFileName(path) : path;

    // "_3fa81c02" at the end of the name; a digit is asked for, so a word of the letters a to f isn't taken for one.
    [GeneratedRegex(@"_(?=[a-f]*[0-9])[0-9a-f]{6,64}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContentHash();
}
