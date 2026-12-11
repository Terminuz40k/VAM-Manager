using VarManager.Core.Index;
using VarManager.Core.OwnContent;

namespace VarManager.Core.TextureSets;

/// <summary>Where a genitals donor comes from (T11-8b). Desktop only.</summary>
public enum GenitalDonorOrigin
{
    /// <summary>VaM's own <c>FemaleBase</c> maps in the VaM folder: always there, the fallback.</summary>
    VamFallback,

    /// <summary>Found by the texture-set index (T8-1) in a package or in your own loose content.</summary>
    Library,

    /// <summary>A file or folder you added to the donor list (stored in settings).</summary>
    Added,
}

/// <summary>
/// A genitals donor before it is checked (docs/phase2/T11-8-genitals-tile.md 3.2): a VaM-layout
/// genitals set, diffuse required, specular, gloss and normal optional. Maps are given in the form
/// Phase 2 jobs take (a plain file's full path, or <c>C:\…\Creator.Package.12.var:/Custom/…</c>).
/// </summary>
public sealed record GenitalDonorSource
{
    /// <summary>Stable key (<see cref="GenitalDonorKeys"/>), the value the settings, user.json and job.json store.</summary>
    public required string Key { get; init; }

    /// <summary>What a list shows: the preset or folder name; "VaM default (FemaleBase)" for the fallback.</summary>
    public required string Name { get; init; }

    public required GenitalDonorOrigin Origin { get; init; }

    /// <summary>Where it is: the package's file name ("Creator.Package.12") or the folder holding the maps.</summary>
    public required string Location { get; init; }

    /// <summary>The package holding it; null for loose files and the fallback.</summary>
    public IndexRecord? Package { get; init; }

    /// <summary>The diffuse map; null when it can't be found (then <see cref="Problem"/> says why).</summary>
    public string? Diffuse { get; init; }

    public string? Specular { get; init; }

    public string? Gloss { get; init; }

    public string? Normal { get; init; }

    /// <summary>Known sizes of the maps by map type ("diffuse", "specular", …), when the index has them.</summary>
    public IReadOnlyDictionary<string, (int Width, int Height)> Sizes { get; init; } = new Dictionary<string, (int, int)>();

    /// <summary>Why the donor can't be used before any image is read (an added folder that's gone); null when fine.</summary>
    public string? Problem { get; init; }

    public bool IsFallback => Origin == GenitalDonorOrigin.VamFallback;

    /// <summary>The optional maps that are present, by map type.</summary>
    public IEnumerable<(string Map, string Input)> OtherMaps()
    {
        if (Specular is not null)
            yield return (TextureSlots.Specular, Specular);
        if (Gloss is not null)
            yield return (TextureSlots.Gloss, Gloss);
        if (Normal is not null)
            yield return (TextureSlots.Normal, Normal);
    }
}

/// <summary>
/// Keys of genitals donors (T11-8b), stored in settings (the default), user.json (per look) and job.json
/// (per job). Version-independent like all user data: <c>Creator.Package:/&lt;entry&gt;</c> for a map in
/// a package, the path relative to the VaM folder for your own loose content, a full path for a file
/// you added, and <see cref="FemaleBase"/> for VaM's own maps. Compared case-insensitively.
/// </summary>
public static class GenitalDonorKeys
{
    /// <summary>VaM's FemaleBase maps, the fallback. Also what "no donor chosen" resolves to.</summary>
    public const string FemaleBase = "vam:FemaleBase";

    /// <summary>The job.json parameter the genitals tile job (T11-8c) takes the job's donor key from.</summary>
    public const string JobParameter = "donor";

    public static bool IsFemaleBase(string? key) => string.Equals(key?.Trim(), FemaleBase, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A key as typed or stored, in the form keys are compared in: trimmed; a full path made canonical
    /// (so "C:/x/genitalsD.png" and "C:\x\genitalsD.png" are the same donor); other keys with '/'.
    /// </summary>
    public static string Normalize(string key)
    {
        var k = key.Trim();
        if (IsFemaleBase(k))
            return FemaleBase;
        try
        {
            if (Path.IsPathFullyQualified(k))
                return Path.GetFullPath(k);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return k;
        }
        return k.Replace('\\', '/');
    }

    /// <summary>Whether two keys name the same donor (case-insensitive, after <see cref="Normalize"/>).</summary>
    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    public static string ForPackage(string packageId, string entry) => packageId + ":/" + entry.Replace('\\', '/').TrimStart('/');

    /// <summary>A loose diffuse map: relative to the VaM folder when it is inside it, else its full path.</summary>
    public static string ForFile(string path, string? vamRoot)
    {
        var full = Path.GetFullPath(path);
        if (string.IsNullOrEmpty(vamRoot))
            return full;
        var relative = Path.GetRelativePath(Path.GetFullPath(vamRoot), full);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? full : relative.Replace('\\', '/');
    }

    /// <summary>
    /// The donor a genitals tile uses: the job's choice, else the look's (user.json), else the default
    /// (settings), else VaM's FemaleBase. Blank values count as not chosen.
    /// </summary>
    public static string Resolve(string? job, string? look, string? defaultDonor)
    {
        foreach (var key in new[] { job, look, defaultDonor })
        {
            if (!string.IsNullOrWhiteSpace(key))
                return Normalize(key);
        }
        return FemaleBase;
    }
}

/// <summary>
/// Finds genitals donors (T11-8b, docs/phase2/T11-8-genitals-tile.md 3.2): VaM's FemaleBase, the
/// genitals diffuse maps the texture-set index knows, and the files and folders you added. Reads no
/// image; only checks that added paths exist. Checking the layout is <c>GenitalDonorCatalog</c>'s job.
/// </summary>
public static class GenitalDonorFinder
{
    public const string FemaleBaseName = "VaM default (FemaleBase)";

    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".tif", ".tiff", ".tga", ".bmp"];

    /// <summary>VaM's FemaleBase folder: <c>&lt;VaM&gt;/Custom/Atom/Person/Textures/FemaleBase</c>.</summary>
    public static string FemaleBaseFolder(string vamRoot) => Path.Combine(vamRoot, "Custom", "Atom", "Person", "Textures", "FemaleBase");

    /// <summary>
    /// VaM's own genitals maps (<c>genitalsD.png</c>, plus <c>genitalsS</c>, <c>G</c> and <c>N</c> when
    /// there), read in place. <c>genitalsD.jpg</c> (white outside the graft) and <c>_backup</c> files
    /// aren't used. With no VaM folder, or no <c>genitalsD.png</c>, the source carries a problem.
    /// </summary>
    public static GenitalDonorSource FemaleBase(string? vamRoot)
    {
        var folder = string.IsNullOrEmpty(vamRoot) ? null : FemaleBaseFolder(vamRoot);
        string? Map(string stem) =>
            folder is null ? null : ImageExtensions.Select(x => Path.Combine(folder, stem + x)).FirstOrDefault(File.Exists);
        var diffuse = folder is null ? null : Path.Combine(folder, "genitalsD.png");
        var found = diffuse is not null && File.Exists(diffuse);
        return new GenitalDonorSource
        {
            Key = GenitalDonorKeys.FemaleBase,
            Name = FemaleBaseName,
            Origin = GenitalDonorOrigin.VamFallback,
            Location = folder ?? "(VaM folder not set)",
            Diffuse = found ? diffuse : null,
            Specular = found ? Map("genitalsS") : null,
            Gloss = found ? Map("genitalsG") : null,
            Normal = found ? Map("genitalsN") : null,
            Problem = folder is null
                ? "The VaM folder isn't set, so VaM's own genitals maps can't be read. Set it in Settings."
                : found ? null : $"VaM's genitalsD.png isn't in {folder}. It ships with VaM.",
        };
    }

    /// <summary>
    /// Donors from the texture-set index: every set (preset, scene or folder) with a genitals diffuse map
    /// that was found, once per map, plus genitals diffuse images in packages and your own loose content
    /// that no set lists. Specular, gloss and normal come from the same set, or for a lone image from its
    /// folder by file name. Maps in VaM's FemaleBase folder are left out (that is the fallback).
    /// </summary>
    /// <param name="sets">The texture set index (<see cref="TextureSetCatalog.Build"/>), favorites first.</param>
    public static IReadOnlyList<GenitalDonorSource> FromLibrary(IEnumerable<TextureSetEntry> sets, PackageIndex? index, OwnContentIndex? own, string? vamRoot)
    {
        var donors = new List<GenitalDonorSource>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var femaleBase = string.IsNullOrEmpty(vamRoot) ? null : Path.GetFullPath(FemaleBaseFolder(vamRoot));

        bool InFemaleBase(string? input) =>
            femaleBase is not null && input is not null && !input.Contains(".var:/", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetDirectoryName(Path.GetFullPath(input)), femaleBase, StringComparison.OrdinalIgnoreCase);

        foreach (var set in sets)
        {
            var diffuse = set.Maps.FirstOrDefault(m => m.Zone == TextureSlots.Genitals && m.Map == TextureSlots.Diffuse && m.Input is not null);
            if (diffuse is null || InFemaleBase(diffuse.Input))
                continue;
            var key = diffuse.Package?.PackageId is { } id && diffuse.Entry is not null
                ? GenitalDonorKeys.ForPackage(id, diffuse.Entry)
                : GenitalDonorKeys.ForFile(diffuse.Input!, vamRoot);
            if (!seen.Add(key))
                continue;
            TextureSetMap? Other(string map) => set.Maps.FirstOrDefault(m => m.Zone == TextureSlots.Genitals && m.Map == map && m.Input is not null);
            var maps = new[] { diffuse, Other(TextureSlots.Specular), Other(TextureSlots.Gloss), Other(TextureSlots.Normal) };
            donors.Add(new GenitalDonorSource
            {
                Key = key,
                Name = set.Label,
                Origin = GenitalDonorOrigin.Library,
                Location = Location(diffuse.Package, diffuse.Input!),
                Package = diffuse.Package,
                Diffuse = diffuse.Input,
                Specular = maps[1]?.Input,
                Gloss = maps[2]?.Input,
                Normal = maps[3]?.Input,
                Sizes = Sizes(maps.Where(m => m is not null).Select(m => (m!.Map, m.Width, m.Height))),
            });
        }

        // Genitals images no set lists (a folder with only a genitals map isn't a texture set).
        if (index is not null)
        {
            // The newest checked version decides, as for sets (TextureSetCatalog.Build): an older
            // version's map isn't offered when the newest version no longer has it.
            foreach (var group in index.Records.Where(r => r.PackageId is not null && r.Content?.TextureImages is not null).GroupBy(r => r.PackageId!, StringComparer.OrdinalIgnoreCase))
            {
                var record = TextureSetCatalog.Newest(group);
                if (record.Content!.TextureImages is not { Count: > 0 } images)
                    continue;
                foreach (var folder in images.GroupBy(i => FolderOf(i.Path), StringComparer.OrdinalIgnoreCase))
                {
                    var maps = GenitalMaps(folder.Select(i => (i.Path, i.Width, i.Height)));
                    if (maps is null)
                        continue;
                    var d = maps[TextureSlots.Diffuse];
                    var key = GenitalDonorKeys.ForPackage(record.PackageId!, d.Path);
                    if (!seen.Add(key))
                        continue;
                    donors.Add(FolderDonor(key, folder.Key, record, maps, p => record.Path + ":/" + p, Location(record, record.Path)));
                }
            }
        }
        if (own is not null)
        {
            foreach (var folder in own.TextureImages.GroupBy(i => Path.GetDirectoryName(i.Path)!, StringComparer.OrdinalIgnoreCase))
            {
                var maps = GenitalMaps(folder.Select(i => (i.Path, i.Width, i.Height)));
                if (maps is null || InFemaleBase(maps[TextureSlots.Diffuse].Path))
                    continue;
                var key = GenitalDonorKeys.ForFile(maps[TextureSlots.Diffuse].Path, vamRoot);
                if (!seen.Add(key))
                    continue;
                donors.Add(FolderDonor(key, folder.Key, null, maps, p => p, folder.Key));
            }
        }
        return donors;
    }

    /// <summary>
    /// Donors from the files and folders you added: a file is a genitals diffuse map (its specular,
    /// gloss and normal are looked up next to it by name); a folder is searched, with its subfolders, for
    /// genitals maps by file name, one donor per folder. A path that is gone, or a folder with no
    /// genitals diffuse map, gives a donor with a <see cref="GenitalDonorSource.Problem"/>, so the list
    /// can say what's wrong.
    /// </summary>
    public static IReadOnlyList<GenitalDonorSource> FromAdded(IEnumerable<string> paths, string? vamRoot)
    {
        var donors = new List<GenitalDonorSource>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            string path;
            try
            {
                path = Path.GetFullPath(raw.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                donors.Add(Broken(raw, $"\"{raw}\" isn't a valid path."));
                continue;
            }
            if (File.Exists(path))
            {
                var folder = Path.GetDirectoryName(path)!;
                var siblings = SafeFiles(folder, SearchOption.TopDirectoryOnly);
                var maps = GenitalMaps(siblings.Select(f => (f, (int?)null, (int?)null)), path) ?? new Dictionary<string, (string Path, int? Width, int? Height)>
                {
                    [TextureSlots.Diffuse] = (path, null, null),
                };
                var key = GenitalDonorKeys.ForFile(path, vamRoot);
                if (seen.Add(key))
                    donors.Add(FolderDonor(key, folder, null, maps, p => p, folder) with { Origin = GenitalDonorOrigin.Added, Name = Path.GetFileNameWithoutExtension(path) });
                continue;
            }
            if (!Directory.Exists(path))
            {
                donors.Add(Broken(path, $"{path} isn't there any more. Remove it from the donor list, or put the files back."));
                continue;
            }
            var found = false;
            foreach (var folder in SafeFiles(path, SearchOption.AllDirectories).GroupBy(f => Path.GetDirectoryName(f)!, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                var maps = GenitalMaps(folder.Select(f => (f, (int?)null, (int?)null)));
                if (maps is null)
                    continue;
                found = true;
                var key = GenitalDonorKeys.ForFile(maps[TextureSlots.Diffuse].Path, vamRoot);
                if (seen.Add(key))
                    donors.Add(FolderDonor(key, folder.Key, null, maps, p => p, folder.Key) with { Origin = GenitalDonorOrigin.Added });
            }
            if (!found)
                donors.Add(Broken(path, $"No genitals diffuse map in {path}. A donor needs a file named like genitalsD.png (specular, gloss and normal are optional)."));
        }
        return donors;
    }

    private static GenitalDonorSource Broken(string path, string problem) => new()
    {
        Key = path,
        Name = Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : path,
        Origin = GenitalDonorOrigin.Added,
        Location = path,
        Problem = problem,
    };

    private static GenitalDonorSource FolderDonor(string key, string folder, IndexRecord? record, IReadOnlyDictionary<string, (string Path, int? Width, int? Height)> maps,
        Func<string, string> input, string location)
    {
        string? Input(string map) => maps.TryGetValue(map, out var m) ? input(m.Path) : null;
        return new GenitalDonorSource
        {
            Key = key,
            Name = folder.Replace('\\', '/').TrimEnd('/').Split('/')[^1],
            Origin = GenitalDonorOrigin.Library,
            Location = location,
            Package = record,
            Diffuse = Input(TextureSlots.Diffuse),
            Specular = Input(TextureSlots.Specular),
            Gloss = Input(TextureSlots.Gloss),
            Normal = Input(TextureSlots.Normal),
            Sizes = Sizes(maps.Select(m => (m.Key, m.Value.Width, m.Value.Height))),
        };
    }

    /// <summary>
    /// The genitals maps among a folder's images by file name (diffuse, specular, gloss, normal), or
    /// null without a genitals diffuse map. <c>_backup</c> copies are skipped. When
    /// <paramref name="diffuse"/> is given it is the diffuse map, whatever its name.
    /// </summary>
    private static Dictionary<string, (string Path, int? Width, int? Height)>? GenitalMaps(IEnumerable<(string Path, int? Width, int? Height)> images, string? diffuse = null)
    {
        var candidates = images
            .Where(i => IsImage(i.Path) && !NameOf(i.Path).Contains("backup", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var found = TextureSetCatalog.FolderMaps(candidates, minMaps: 1)
            .Where(m => m.Zone == TextureSlots.Genitals && m.Map is TextureSlots.Diffuse or TextureSlots.Specular or TextureSlots.Gloss or TextureSlots.Normal)
            .ToDictionary(m => m.Map, m => (m.Path, m.Width, m.Height));
        if (diffuse is not null)
            found[TextureSlots.Diffuse] = (diffuse, null, null);
        return found.ContainsKey(TextureSlots.Diffuse) ? found : null;
    }

    private static IReadOnlyDictionary<string, (int Width, int Height)> Sizes(IEnumerable<(string Map, int? Width, int? Height)> maps)
    {
        var sizes = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (map, w, h) in maps)
        {
            if (w is > 0 && h is > 0)
                sizes[map] = (w.Value, h.Value);
        }
        return sizes;
    }

    private static string Location(IndexRecord? package, string input) =>
        package is not null ? Path.GetFileNameWithoutExtension(package.Path) : Path.GetDirectoryName(input) ?? input;

    private static string FolderOf(string entry)
    {
        var slash = entry.LastIndexOf('/');
        return slash < 0 ? "" : entry[..slash];
    }

    private static string NameOf(string path) => path.Replace('\\', '/')[(path.Replace('\\', '/').LastIndexOf('/') + 1)..];

    private static bool IsImage(string path) => ImageExtensions.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    private static List<string> SafeFiles(string folder, SearchOption option)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*", new EnumerationOptions
            {
                RecurseSubdirectories = option == SearchOption.AllDirectories,
                IgnoreInaccessible = true,
                MaxRecursionDepth = 8,
            }).Where(IsImage).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
