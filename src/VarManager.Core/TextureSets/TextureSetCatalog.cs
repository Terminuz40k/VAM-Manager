using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Shared;

namespace VarManager.Core.TextureSets;

/// <summary>Where a texture set was found (T8-1). Desktop only.</summary>
public enum TextureSetKind
{
    /// <summary>A preset's <c>textures</c> storable (.vap, or a legacy .json under Saves/Person).</summary>
    Preset,

    /// <summary>A Person atom's <c>textures</c> storable in a scene.</summary>
    Scene,

    /// <summary>A folder of images under Custom/Atom/Person/Textures that no preset or scene points at; zones guessed from file names.</summary>
    Folder,
}

/// <summary>
/// One map of a texture set, resolved against the index (T8-1).
/// </summary>
/// <param name="Path">The path as the preset or scene writes it, or the entry/file for a folder set.</param>
/// <param name="Input">
/// Where to read it, in the form Phase 2 jobs take: <c>C:\…\Creator.Package.12.var:/Custom/…</c> for a
/// file in a package, or a loose file's full path. Null when the file isn't in the library.
/// </param>
/// <param name="Package">The package file holding it; null for a loose file or when not found.</param>
/// <param name="Entry">The entry inside <paramref name="Package"/>; null for a loose file.</param>
public sealed record TextureSetMap(string Zone, string Map, string Path, string? Input, IndexRecord? Package, string? Entry, int? Width, int? Height)
{
    /// <summary>
    /// A file the user picked by hand in the Texture Studio (T9-6), anywhere on disk: only read, never
    /// moved or changed. Never stored; the catalog never sets it.
    /// </summary>
    public bool IsLoose { get; init; }
}

/// <summary>A texture set as the Texture Studio pickers show it (T8-1, used by T9-1's body set picker).</summary>
public sealed record TextureSetEntry
{
    /// <summary>Stable key for favorites (<see cref="TextureSetKey"/>): the same across rescans and package versions.</summary>
    public required string Key { get; init; }

    public required TextureSetKind Kind { get; init; }

    /// <summary>What a picker shows: the preset name, scene name and atom, or folder name.</summary>
    public required string Label { get; init; }

    /// <summary>The package it is in (newest version, installed copy first); null for your own loose content.</summary>
    public IndexRecord? Package { get; init; }

    /// <summary>The preset, scene or folder: an entry in <see cref="Package"/>, or a full path for loose content.</summary>
    public required string Source { get; init; }

    /// <summary>The Person atom in a scene; null otherwise.</summary>
    public string? Atom { get; init; }

    /// <summary>The VaM character the file names, if any. No file records the UV set; it follows from the character (open check O2).</summary>
    public string? Character { get; init; }

    public IReadOnlyList<TextureSetMap> Maps { get; init; } = [];

    public bool IsFavorite { get; init; }

    /// <summary>The zones with at least one map, in VaM's order.</summary>
    public IReadOnlyList<string> Zones => TextureSlots.Zones.Where(z => Maps.Any(m => m.Zone == z)).ToList();

    /// <summary>The largest width of its maps whose size is known; null when none is.</summary>
    public int? Resolution => Maps.Max(m => m.Width);

    /// <summary>
    /// The map to show when the preset or scene has no thumbnail of its own: the first diffuse map
    /// (face, torso, limbs, genitals) that was found, else the first map found.
    /// </summary>
    public TextureSetMap? PreviewMap =>
        Maps.Where(m => m.Input is not null).OrderBy(m => m.Map == TextureSlots.Diffuse ? 0 : 1).ThenBy(m => TextureSlots.Order(m.Zone, m.Map)).FirstOrDefault();

    /// <summary>The preset or scene's own thumbnail (.jpg next to it), as an entry in <see cref="Package"/> or a loose file; null for a folder.</summary>
    public string? ThumbnailItem => Kind == TextureSetKind.Folder ? null : Source;
}

/// <summary>
/// Keys for texture set favorites (T8-1). Version-independent, like all user data:
/// <c>Creator.Package:/&lt;entry&gt;</c> for a preset, plus <c>#&lt;atom&gt;</c> for a scene's Person,
/// and <c>Creator.Package:/&lt;folder&gt;/</c> for a folder set. Loose content uses its path relative
/// to the VaM folder ("Custom/Atom/Person/Appearance/Me/Look.vap"), '/'-separated.
/// Compared case-insensitively.
/// </summary>
public static class TextureSetKey
{
    public static string For(string? packageId, string source, string? atom, bool folder)
    {
        var path = source.Replace('\\', '/').Trim('/');
        if (folder)
            path += "/";
        var key = packageId is null ? path : packageId + ":/" + path;
        return atom is null ? key : key + "#" + atom;
    }
}

/// <summary>
/// The texture set index (T8-1): every texture set in the library's packages and in your own loose
/// files, built from what the scans stored (index.json and owncontent.json), so building it reads no
/// files. For each package the newest version is used (an installed copy before Keep, archive and
/// inbox ones), so a set appears once. Maps pointing at other packages are resolved through the
/// index the way VaM resolves them (<c>.latest</c>, <c>.12</c>, <c>.min12</c>).
/// </summary>
public static class TextureSetCatalog
{
    /// <param name="vamRoot">The VaM folder, for loose content keys and VaM-relative paths; null when not set.</param>
    /// <param name="isFavorite">Whether a key is a favorite (<c>UserStore.IsTextureSetFavorite</c>).</param>
    public static IReadOnlyList<TextureSetEntry> Build(PackageIndex index, OwnContentIndex? own, string? vamRoot, Func<string, bool>? isFavorite = null)
    {
        var context = new Context(index, own, vamRoot);
        var entries = new List<TextureSetEntry>();
        foreach (var group in index.Records.Where(r => r.PackageId is not null && r.Content?.TextureSets is not null).GroupBy(r => r.PackageId!, PackageName.Comparer))
            AddPackage(entries, context, Best(group));
        if (own is not null)
            AddLoose(entries, context, own);
        return Ordered(isFavorite is null ? entries : entries.Select(e => e with { IsFavorite = isFavorite(e.Key) }));
    }

    /// <summary>Favorites first, then by label, then by key: the order T9-1's pickers list them in.</summary>
    public static IReadOnlyList<TextureSetEntry> Ordered(IEnumerable<TextureSetEntry> entries) =>
        entries.OrderByDescending(e => e.IsFavorite)
            .ThenBy(e => e.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void AddPackage(List<TextureSetEntry> entries, Context context, IndexRecord record)
    {
        var content = record.Content!;
        var images = Images(record);
        var referencedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in content.TextureSets!)
        {
            var maps = new List<TextureSetMap>();
            foreach (var slot in set.Maps)
            {
                var local = TexturePaths.LocalEntry(slot.Path, set.Source);
                if (local is not null)
                {
                    referencedFolders.Add(Folder(local));
                    var known = images.GetValueOrDefault(local);
                    maps.Add(new TextureSetMap(slot.Zone, slot.Map, slot.Path, Input(record, local), record, local, slot.Width ?? known?.Width, slot.Height ?? known?.Height));
                }
                else
                {
                    maps.Add(context.Resolve(slot));
                }
            }
            entries.Add(SetEntry(record.PackageId, record, set, maps));
        }

        // Folders of images no preset or scene in the package points at.
        foreach (var folder in images.Values.GroupBy(i => Folder(i.Path), StringComparer.OrdinalIgnoreCase))
        {
            if (referencedFolders.Contains(folder.Key))
                continue;
            var maps = FolderMaps(folder.Select(i => (i.Path, i.Width, i.Height)))
                .Select(m => new TextureSetMap(m.Zone, m.Map, m.Path, Input(record, m.Path), record, m.Path, m.Width, m.Height))
                .ToList();
            if (maps.Count > 0)
                entries.Add(FolderEntry(record.PackageId, record, folder.Key, maps));
        }
    }

    private static void AddLoose(List<TextureSetEntry> entries, Context context, OwnContentIndex own)
    {
        var referencedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in own.TextureSets)
        {
            var maps = new List<TextureSetMap>();
            foreach (var slot in set.Maps)
            {
                if (TexturePaths.TryReference(slot.Path, out _, out _) || TexturePaths.IsVamRelative(slot.Path))
                {
                    var map = context.Resolve(slot);
                    if (map.Package is null && map.Input is not null)
                        referencedFolders.Add(Path.GetDirectoryName(map.Input)!);
                    maps.Add(map);
                    continue;
                }
                // A bare name next to the preset (SELF:/ means nothing outside a package).
                var relative = slot.Path.StartsWith("SELF:/", StringComparison.OrdinalIgnoreCase) ? slot.Path[6..] : slot.Path;
                var file = TryFullPath(Path.GetDirectoryName(set.Source)!, relative);
                var image = file is null ? null : context.LooseImage(file);
                if (image is not null)
                    referencedFolders.Add(Path.GetDirectoryName(file!)!);
                maps.Add(new TextureSetMap(slot.Zone, slot.Map, slot.Path, image?.Path, null, null, image?.Width, image?.Height));
            }
            var source = context.LooseKeyPath(set.Source);
            entries.Add(SetEntry(null, null, set, maps) with { Key = TextureSetKey.For(null, source, set.Atom, folder: false) });
        }

        foreach (var folder in own.TextureImages.GroupBy(i => Path.GetDirectoryName(i.Path)!, StringComparer.OrdinalIgnoreCase))
        {
            if (referencedFolders.Contains(folder.Key))
                continue;
            var maps = FolderMaps(folder.Select(i => (i.Path, i.Width, i.Height)))
                .Select(m => new TextureSetMap(m.Zone, m.Map, m.Path, m.Path, null, null, m.Width, m.Height))
                .ToList();
            if (maps.Count > 0)
                entries.Add(FolderEntry(null, null, folder.Key, maps) with { Key = TextureSetKey.For(null, context.LooseKeyPath(folder.Key), null, folder: true) });
        }
    }

    private static TextureSetEntry SetEntry(string? packageId, IndexRecord? record, TextureSetFound set, IReadOnlyList<TextureSetMap> maps)
    {
        var isScene = set.Atom is not null;
        var name = Name(set.Source);
        return new TextureSetEntry
        {
            Key = TextureSetKey.For(packageId, set.Source, set.Atom, folder: false),
            Kind = isScene ? TextureSetKind.Scene : TextureSetKind.Preset,
            Label = isScene ? $"{name} ({set.Atom})" : name,
            Package = record,
            Source = set.Source,
            Atom = set.Atom,
            Character = set.Character,
            Maps = maps,
        };
    }

    private static TextureSetEntry FolderEntry(string? packageId, IndexRecord? record, string folder, IReadOnlyList<TextureSetMap> maps) => new()
    {
        Key = TextureSetKey.For(packageId, folder, null, folder: true),
        Kind = TextureSetKind.Folder,
        Label = folder.Replace('\\', '/').TrimEnd('/').Split('/')[^1],
        Package = record,
        Source = folder,
        Maps = maps,
    };

    /// <summary>A folder no preset points at needs at least this many skin maps to count as a set.</summary>
    public const int MinFolderMaps = 2;

    /// <summary>
    /// The skin maps among a folder's images, by file name. When two images claim the same slot, one
    /// whose name says the map ("TorsoD") beats one that doesn't ("Torso"); then the first by name.
    /// Fewer than <paramref name="minMaps"/> (<see cref="MinFolderMaps"/>) maps give none: a lone image is
    /// more likely an overlay. A folder the user picked by hand (T9-6) passes 1.
    /// </summary>
    public static IReadOnlyList<(string Zone, string Map, string Path, int? Width, int? Height)> FolderMaps(IEnumerable<(string Path, int? Width, int? Height)> images, int minMaps = MinFolderMaps)
    {
        var chosen = new Dictionary<(string, string), (string Path, int? W, int? H, bool Named)>();
        foreach (var (path, w, h) in images.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase))
        {
            var name = path.Replace('\\', '/')[(path.Replace('\\', '/').LastIndexOf('/') + 1)..];
            if (!TextureFileNames.TryClassify(name, out var zone, out var map, out var named))
                continue;
            if (chosen.TryGetValue((zone, map), out var have) && (have.Named || !named))
                continue;
            chosen[(zone, map)] = (path, w, h, named);
        }
        if (chosen.Count < Math.Max(1, minMaps))
            return [];
        return chosen.OrderBy(c => TextureSlots.Order(c.Key.Item1, c.Key.Item2))
            .Select(c => (c.Key.Item1, c.Key.Item2, c.Value.Path, c.Value.W, c.Value.H))
            .ToList();
    }

    /// <summary>The newest version, then the installed copy before Keep, archive and inbox, then not a re-upload.</summary>
    public static IndexRecord Newest(IEnumerable<IndexRecord> records) => Best(records);

    private static IndexRecord Best(IEnumerable<IndexRecord> records) =>
        records.OrderByDescending(r => r.Version ?? -1)
            .ThenBy(r => LocationRank(r.Location))
            .ThenBy(r => r.IsReupload)
            .ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .First();

    private static int LocationRank(PackageLocation location) => location switch
    {
        PackageLocation.AddonPackages => 0,
        PackageLocation.Keep => 1,
        PackageLocation.Archive => 2,
        _ => 3,
    };

    private static Dictionary<string, TextureImage> Images(IndexRecord record)
    {
        var images = new Dictionary<string, TextureImage>(StringComparer.OrdinalIgnoreCase);
        foreach (var image in record.Content?.TextureImages ?? [])
            images[image.Path] = image;
        return images;
    }

    private static string Input(IndexRecord record, string entry) => record.Path + ":/" + entry;

    /// <summary>A slot path under a folder as a full path; null when the slot holds characters no path can (it then stays unresolved).</summary>
    private static string? TryFullPath(string folder, string relative)
    {
        try
        {
            if (relative.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return null;
            return Path.GetFullPath(Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string Folder(string entry)
    {
        var slash = entry.LastIndexOf('/');
        return slash < 0 ? "" : entry[..slash];
    }

    /// <summary>The file name without folder, extension or VaM's "Preset_" prefix.</summary>
    private static string Name(string source)
    {
        var name = Path.GetFileNameWithoutExtension(source.Replace('\\', '/').Split('/')[^1]);
        return name.StartsWith("Preset_", StringComparison.OrdinalIgnoreCase) && name.Length > 7 ? name[7..] : name;
    }

    /// <summary>Lookups shared by every set: packages by id, loose images by path.</summary>
    private sealed class Context
    {
        private readonly PackageIndex _index;
        private readonly string? _vamRoot;
        private readonly Dictionary<string, LooseTextureImage> _loose = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, TextureImage>> _imagesByPackage = new(StringComparer.OrdinalIgnoreCase);

        public Context(PackageIndex index, OwnContentIndex? own, string? vamRoot)
        {
            _index = index;
            _vamRoot = string.IsNullOrEmpty(vamRoot) ? null : Path.GetFullPath(vamRoot);
            foreach (var image in own?.TextureImages ?? [])
                _loose[image.Path] = image;
        }

        public LooseTextureImage? LooseImage(string path) => _loose.GetValueOrDefault(path);

        /// <summary>A loose path relative to the VaM folder ('/'-separated), or the full path when it is outside it.</summary>
        public string LooseKeyPath(string path)
        {
            if (_vamRoot is null)
                return path;
            var relative = Path.GetRelativePath(_vamRoot, path);
            return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative.Replace('\\', '/');
        }

        /// <summary>A slot that points at another package or at a VaM-relative path.</summary>
        public TextureSetMap Resolve(TextureSlotPath slot)
        {
            if (TexturePaths.TryReference(slot.Path, out var reference, out var entry))
            {
                var record = Find(reference!);
                if (record is null)
                    return new TextureSetMap(slot.Zone, slot.Map, slot.Path, null, null, null, slot.Width, slot.Height);
                var image = ImagesOf(record).GetValueOrDefault(entry);
                return new TextureSetMap(slot.Zone, slot.Map, slot.Path, Input(record, entry), record, entry, slot.Width ?? image?.Width, slot.Height ?? image?.Height);
            }
            if (TexturePaths.IsVamRelative(slot.Path) && _vamRoot is not null)
            {
                var file = TryFullPath(_vamRoot, slot.Path.Trim());
                var image = file is null ? null : LooseImage(file);
                return new TextureSetMap(slot.Zone, slot.Map, slot.Path, image?.Path, null, null, image?.Width, image?.Height);
            }
            return new TextureSetMap(slot.Zone, slot.Map, slot.Path, null, null, null, slot.Width, slot.Height);
        }

        /// <summary>The package file VaM would load for the reference: the version it resolves to, installed copy first.</summary>
        private IndexRecord? Find(PackageReference reference)
        {
            var candidates = _index.ByPackageId(reference.PackageId).Where(r => !r.Unreadable && r.Name is not null).ToList();
            if (candidates.Count == 0 || !reference.TryResolve(candidates.Select(r => r.Name!), out var resolved))
                return null;
            return Best(candidates.Where(r => r.Version == resolved.Version));
        }

        private Dictionary<string, TextureImage> ImagesOf(IndexRecord record)
        {
            if (!_imagesByPackage.TryGetValue(record.Path, out var images))
                _imagesByPackage[record.Path] = images = Images(record);
            return images;
        }
    }
}
