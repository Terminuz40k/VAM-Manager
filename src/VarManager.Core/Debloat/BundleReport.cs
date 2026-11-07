using VarManager.Core.Index;

namespace VarManager.Core.Debloat;

/// <summary>
/// One item a look bundles (D14-7): how it compares with the installed packages, and who probably
/// made it, guessed from its folder (Custom/Clothing/Female/&lt;Creator&gt;/...).
/// </summary>
/// <param name="Original">The installed package with an identical copy; set when <see cref="Status"/> is Matched.</param>
/// <param name="Size">Uncompressed size of the item's files.</param>
/// <param name="Creator">The guessed creator; null when the item sits directly in its kind's folder.</param>
/// <param name="IsOwn">Made for this look by its own creator, so there is no original to find.</param>
public sealed record BundledItem(AssetItem Item, MatchStatus Status, IndexRecord? Original, long Size, string? Creator, bool IsOwn)
{
    /// <summary>"Alisa" for a hair or clothing item or morph; the file name for a texture.</summary>
    public string Name => Item.Kind == AssetKind.Texture ? Path.GetFileName(Item.Key) : Item.Name;
}

/// <summary>What a look bundles, grouped the way the detail pane shows it (D14-7).</summary>
public sealed record BundleReport(IReadOnlyList<BundledItem> Items)
{
    public static readonly BundleReport Empty = new([]);

    /// <summary>Items with an identical original installed: de-bloat removes these.</summary>
    public IReadOnlyList<BundledItem> CanDebloat => Items.Where(i => i.Status == MatchStatus.Matched).ToList();

    /// <summary>Items whose original is installed in part: some files differ, so they stay bundled.</summary>
    public IReadOnlyList<BundledItem> Differs => Items.Where(i => i.Status == MatchStatus.Modified).ToList();

    /// <summary>Other creators' items with no original installed.</summary>
    public IReadOnlyList<BundledItem> NotInstalled => Items.Where(i => i.Status == MatchStatus.Unmatched && !i.IsOwn).ToList();

    /// <summary>Items the look's own creator made for it.</summary>
    public IReadOnlyList<BundledItem> Own => Items.Where(i => i.Status == MatchStatus.Unmatched && i.IsOwn).ToList();

    public long CanDebloatSize => CanDebloat.Sum(i => i.Size);

    public static BundleReport Build(IndexRecord look, IReadOnlyList<ItemMatch> matches) =>
        new(matches
            .Select(m =>
            {
                var creator = BundleOrigin.Creator(m.Item);
                var own = creator is not null && string.Equals(creator, look.Creator, StringComparison.OrdinalIgnoreCase);
                return new BundledItem(m.Item, m.Status, m.Target, m.Size, creator, own);
            })
            .ToList());
}

/// <summary>A VaM Hub search for a bundled item whose original isn't installed (D14-9).</summary>
public static class HubSearch
{
    /// <summary>The Hub's resource search (XenForo); the keywords are the guessed creator and the item's name.</summary>
    public const string SearchUrl = "https://hub.virtamate.com/search/search?t=resource&keywords=";

    /// <summary>The search address for an item with no original installed; null for every other item.</summary>
    public static string? Url(BundledItem item)
    {
        if (item.Status != MatchStatus.Unmatched || item.IsOwn)
            return null;
        var keywords = item.Creator is null ? item.Name : $"{item.Creator} {item.Name}";
        return SearchUrl + Uri.EscapeDataString(keywords.Replace('_', ' ').Trim());
    }
}

/// <summary>Guesses who made a bundled item from where VaM's folder layout puts it.</summary>
public static class BundleOrigin
{
    /// <summary>
    /// The folder under the kind's root: Custom/Hair/Female/&lt;Creator&gt;/..., Custom/Atom/Person/Morphs/female/&lt;Creator&gt;/...,
    /// Custom/Atom/Person/Textures/&lt;Creator&gt;/.... A file directly in the root gives the part of its name
    /// before "_" or " - " ("AQ_Roxanne - Body.vmi" is AQ's). A folder name is cut at " - " too ("asco - Expressions").
    /// </summary>
    public static string? Creator(AssetItem item)
    {
        var parts = item.Key.Split('/');
        var at = item.Kind switch
        {
            AssetKind.Morph => 5,
            AssetKind.Texture => 4,
            _ => 3,
        };
        if (parts.Length <= at)
            return null;
        if (parts.Length > at + 1)
            return Clean(Cut(parts[at], " - "));
        var stem = Path.GetFileNameWithoutExtension(parts[at]);
        var cut = Cut(Cut(stem, " - "), "_");
        return cut.Length < stem.Length ? Clean(cut) : null;
    }

    private static string Cut(string name, string separator)
    {
        var i = name.IndexOf(separator, StringComparison.Ordinal);
        return i > 0 ? name[..i] : name;
    }

    private static string? Clean(string name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();
}
