using System.Text;
using VarManager.Textures.Daz;

namespace VarManager.Textures.Converter;

/// <summary>Where an assignment came from, strongest last.</summary>
public enum AssignmentSource
{
    Heuristic,
    Preset,
    Override,
}

/// <summary>One file the converter will read as <paramref name="Type"/> of source map <paramref name="Map"/>.</summary>
public sealed record AssignedMap(string Map, MapType Type, string File, AssignmentSource Source, string Reason);

/// <summary>A file of the skin that the assignment leaves out, and why.</summary>
public sealed record UnusedFile(string File, string Reason);

public enum AssignmentIssueKind
{
    /// <summary>No source map has a diffuse image (before T11-10: any map without one). Blocks conversion.</summary>
    MissingDiffuse,

    /// <summary>Several files fit one map and type; none was picked. Blocks conversion.</summary>
    Ambiguous,

    /// <summary>An override names a map the route doesn't have, or a file that doesn't exist. Blocks conversion.</summary>
    BadOverride,

    /// <summary>A map type is there for some maps but not all, for example normals without a legs normal map.</summary>
    PartialType,

    /// <summary>A preset image wasn't found; the heuristics filled that slot if they could.</summary>
    PresetImageNotFound,

    /// <summary>Something worth a look that changes nothing, for example a layered preset image.</summary>
    Note,

    /// <summary>
    /// A source map has no diffuse image while others have (T11-10): the tiles that read it aren't
    /// converted, the rest are. Doesn't block.
    /// </summary>
    MapNotConverted,
}

/// <summary>A problem with an assignment, with the candidate files where there are any.</summary>
public sealed record AssignmentIssue(AssignmentIssueKind Kind, string? Map, MapType? Type, string Message, IReadOnlyList<string> Candidates)
{
    /// <summary>True when the converter must not run until the user resolves it.</summary>
    public bool Blocking => Kind is AssignmentIssueKind.MissingDiffuse or AssignmentIssueKind.Ambiguous or AssignmentIssueKind.BadOverride;
}

/// <summary>
/// The user's correction for one map and type: <see cref="File"/> is the image to use, or null to use
/// none. The CLI and UI build these from flags like <c>head:normal=path</c> (see <see cref="Parse"/>).
/// </summary>
public sealed record SourceMapOverride(string Map, MapType Type, string? File)
{
    /// <summary>
    /// Reads <c>map[:type]=file</c>; the type defaults to diffuse and an empty file means "none".
    /// Throws <see cref="FormatException"/> with a message for the user.
    /// </summary>
    public static SourceMapOverride Parse(string text)
    {
        var equals = text.IndexOf('=');
        if (equals <= 0)
            throw new FormatException($"Expected map[:type]=file, got \"{text}\".");
        var slot = text[..equals].Trim();
        var file = text[(equals + 1)..].Trim().Trim('"');
        var colon = slot.IndexOf(':');
        var map = colon < 0 ? slot : slot[..colon].Trim();
        var type = MapType.Diffuse;
        if (colon >= 0 && !Enum.TryParse(slot[(colon + 1)..].Trim(), ignoreCase: true, out type))
            throw new FormatException($"Unknown map type in \"{text}\". Use one of: {string.Join(", ", Enum.GetNames<MapType>()).ToLowerInvariant()}.");
        return new SourceMapOverride(map, type, file.Length == 0 ? null : file);
    }
}

/// <summary>What to assign from, besides the skin's files.</summary>
public sealed class SourceMapOptions
{
    /// <summary>A DAZ material preset for the skin; its images win over the file name heuristics.</summary>
    public DufMaterialPreset? Preset { get; init; }

    /// <summary>DAZ content library roots, to find the files a preset names (<c>/Runtime/Textures/...</c>).</summary>
    public IReadOnlyList<string> LibraryRoots { get; init; } = [];

    /// <summary>The user's corrections; they win over everything.</summary>
    public IReadOnlyList<SourceMapOverride> Overrides { get; init; } = [];

    /// <summary>The keyword lists; the embedded defaults when null.</summary>
    public SourceMapKeywords? Keywords { get; init; }
}

/// <summary>
/// Which image is which source map and map type for a route (T11-5): the result the user confirms
/// before converting (SPEC 15.6). A route map without a diffuse image isn't converted (T11-10), but at
/// least one map needs one; the other types are optional.
/// </summary>
public sealed record SourceMapAssignment(
    string RouteId,
    IReadOnlyList<string> Maps,
    IReadOnlyList<AssignedMap> Assigned,
    IReadOnlyList<AssignmentIssue> Issues,
    IReadOnlyList<UnusedFile> Unused)
{
    /// <summary>True when nothing blocks conversion.</summary>
    public bool Ready => !Issues.Any(i => i.Blocking);

    /// <summary>The file for a map and type, or null.</summary>
    public string? FileFor(string map, MapType type) =>
        Assigned.FirstOrDefault(a => string.Equals(a.Map, map, StringComparison.OrdinalIgnoreCase) && a.Type == type)?.File;

    /// <summary>A plain-text summary for the user to confirm: file names only, map by map, then issues and unused files.</summary>
    public string Describe()
    {
        var text = new StringBuilder();
        text.AppendLine($"Route {RouteId}: {(Ready ? "ready" : "needs your input")}");
        foreach (var map in Maps)
        {
            text.AppendLine($"  {map}");
            foreach (var a in Assigned.Where(a => a.Map == map).OrderBy(a => a.Type))
                text.AppendLine($"    {a.Type.ToString().ToLowerInvariant(),-9} {Path.GetFileName(a.File)}  ({a.Source.ToString().ToLowerInvariant()}: {a.Reason})");
        }
        foreach (var issue in Issues)
        {
            text.AppendLine($"  {(issue.Blocking ? "ERROR" : "note")}: {issue.Message}");
            foreach (var candidate in issue.Candidates)
                text.AppendLine($"    - {Path.GetFileName(candidate)}");
        }
        foreach (var unused in Unused)
            text.AppendLine($"  unused: {Path.GetFileName(unused.File)} ({unused.Reason})");
        return text.ToString();
    }
}

/// <summary>
/// Decides which image file is which source map and map type for a route (T11-5, SPEC 15.6): a DAZ
/// material preset first, then file name heuristics, with the user's overrides on top. Never looks at
/// image content (texture hard rule 10).
/// </summary>
public static class SourceMapAssigner
{
    /// <summary>The image formats the converter can read (WPF codecs).</summary>
    public static readonly IReadOnlySet<string> ImageExtensions =
        new HashSet<string>([".jpg", ".jpeg", ".png", ".tif", ".tiff", ".bmp"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Assigns the images directly in <paramref name="folder"/> (subfolders often hold alternatives).
    /// When the folder itself has no images, as when a skin keeps them in a <c>Diffuse\</c> subfolder,
    /// its subfolders are used instead.
    /// </summary>
    public static SourceMapAssignment AssignFolder(TileTable route, string folder, SourceMapOptions? options = null)
    {
        var top = Directory.EnumerateFiles(folder).ToList();
        return Assign(route, top.Any(f => ImageExtensions.Contains(Path.GetExtension(f)))
            ? top
            : Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories), options);
    }

    /// <summary>
    /// Assigns <paramref name="files"/> (non-images are skipped) to the maps of <paramref name="route"/>.
    /// Order: heuristics, then the preset replaces what it covers, then the overrides.
    /// </summary>
    public static SourceMapAssignment Assign(TileTable route, IEnumerable<string> files, SourceMapOptions? options = null)
    {
        options ??= new SourceMapOptions();
        var keywords = options.Keywords ?? SourceMapKeywords.Default;
        var maps = route.MapNames.ToList();
        var images = files.Where(f => ImageExtensions.Contains(Path.GetExtension(f)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

        var slots = new Dictionary<(string Map, MapType Type), AssignedMap?>();
        var issues = new List<AssignmentIssue>();
        var ambiguous = new Dictionary<(string, MapType), AssignmentIssue>();
        var unusedReasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        Heuristics(route, keywords, images, slots, ambiguous, unusedReasons);
        if (options.Preset is not null)
            Preset(route, keywords, options.Preset, options.LibraryRoots, images, slots, ambiguous, issues);
        Overrides(maps, options.Overrides, slots, ambiguous, issues);

        if (string.Equals(route.RouteId, "g2f", StringComparison.OrdinalIgnoreCase))
            issues.Add(new AssignmentIssue(AssignmentIssueKind.Note, null, null,
                "The G2F surface grouping is assumed, not verified (SPEC 15.5): check the converted tiles in the review sheet.", []));
        issues.InsertRange(0, ambiguous.Values);
        var assigned = slots.Values.OfType<AssignedMap>()
            .OrderBy(a => maps.FindIndex(m => string.Equals(m, a.Map, StringComparison.OrdinalIgnoreCase))).ThenBy(a => a.Type).ToList();

        // T11-10: a skin with only some maps (a face only) converts those; only a skin with none is stuck.
        var withoutDiffuse = maps.Where(m => !assigned.Any(a => a.Map == m && a.Type == MapType.Diffuse) && !ambiguous.ContainsKey((m, MapType.Diffuse))).ToList();
        if (withoutDiffuse.Count == maps.Count)
            issues.Insert(0, new AssignmentIssue(AssignmentIssueKind.MissingDiffuse, null, MapType.Diffuse,
                $"No diffuse image for any map of this route ({string.Join(", ", maps)}).", []));
        else
            foreach (var map in withoutDiffuse)
                issues.Insert(0, new AssignmentIssue(AssignmentIssueKind.MapNotConverted, map, MapType.Diffuse,
                    $"No {map} image: the {map} map won't be converted.", []));
        foreach (var type in assigned.Select(a => a.Type).Where(t => t != MapType.Diffuse).Distinct().Order())
        {
            var without = maps.Where(m => !assigned.Any(a => a.Map == m && a.Type == type) && !ambiguous.ContainsKey((m, type)) && !withoutDiffuse.Contains(m)).ToList();
            if (without.Count > 0)
                issues.Add(new AssignmentIssue(AssignmentIssueKind.PartialType, null, type,
                    $"There is a {Lower(type)} image for some maps but not for {string.Join(", ", without)}.", []));
        }

        var used = new HashSet<string>(assigned.Select(a => a.File), StringComparer.OrdinalIgnoreCase);
        var candidates = new HashSet<string>(ambiguous.Values.SelectMany(i => i.Candidates), StringComparer.OrdinalIgnoreCase);
        var unused = images.Where(f => !used.Contains(f) && !candidates.Contains(f))
            .Select(f => new UnusedFile(f, unusedReasons.GetValueOrDefault(f) ?? "replaced by the preset or an override")).ToList();
        return new SourceMapAssignment(route.RouteId, maps, assigned, issues, unused);
    }

    /// <summary>
    /// One candidate per file from its name. Per map and type, a file whose name states the type beats
    /// one whose type is only assumed (diffuse); two of the same strength are ambiguous.
    /// </summary>
    private static void Heuristics(TileTable route, SourceMapKeywords keywords, List<string> images,
        Dictionary<(string, MapType), AssignedMap?> slots, Dictionary<(string, MapType), AssignmentIssue> ambiguous,
        Dictionary<string, string> unusedReasons)
    {
        var hasUdim = route.Udim.Count > 0 || route.IgnoredUdim.Count > 0;
        var candidates = new List<(string Map, MapType Type, bool Stated, string File, string Reason)>();
        foreach (var file in images)
        {
            var words = SourceMapKeywords.Words(Path.GetFileNameWithoutExtension(file));
            var type = keywords.TypeOf(words, out var other);
            if (other)
            {
                unusedReasons[file] = "a map type the converter doesn't read";
                continue;
            }

            string? map;
            string how;
            if (hasUdim && SourceMapKeywords.UdimOf(words) is { } tile)
            {
                map = route.MapForUdim(tile);
                how = $"UDIM {tile}";
                if (map is null)
                {
                    unusedReasons[file] = route.IgnoredUdim.Contains(tile) ? $"UDIM {tile} isn't converted" : $"UDIM {tile} isn't a tile of this route";
                    continue;
                }
            }
            else
            {
                map = keywords.MapOf(route.RouteId, words);
                how = "name";
                if (map is null)
                {
                    unusedReasons[file] = "the name doesn't name a map of this route";
                    continue;
                }
            }
            candidates.Add((map, type ?? MapType.Diffuse, type is not null, file,
                type is null ? $"{how}, type assumed" : how));
        }

        foreach (var group in candidates.GroupBy(c => (c.Map, c.Type)))
        {
            var best = group.Any(c => c.Stated) ? group.Where(c => c.Stated).ToList() : group.ToList();
            if (best.Count == 1)
            {
                slots[group.Key] = new AssignedMap(group.Key.Map, group.Key.Type, best[0].File, AssignmentSource.Heuristic, best[0].Reason);
                foreach (var weaker in group.Where(c => c.File != best[0].File))
                    unusedReasons[weaker.File] = $"its type is only assumed; another file is the {Lower(group.Key.Type)} {group.Key.Map} map";
            }
            else
            {
                ambiguous[group.Key] = new AssignmentIssue(AssignmentIssueKind.Ambiguous, group.Key.Map, group.Key.Type,
                    $"{best.Count} files could be the {Lower(group.Key.Type)} {group.Key.Map} map; choose one.", best.Select(c => c.File).ToList());
                foreach (var weaker in group.Except(best))
                    unusedReasons[weaker.File] = $"its type is only assumed; other files state {Lower(group.Key.Type)}";
            }
        }
    }

    /// <summary>
    /// The preset's images, by surface: a surface's map comes from the route's tile table (figure group,
    /// then graft group), or from a UDIM number in the image name. When the surfaces of one map disagree,
    /// the image most of them use wins; a tie is ambiguous.
    /// </summary>
    private static void Preset(TileTable route, SourceMapKeywords keywords, DufMaterialPreset preset, IReadOnlyList<string> libraryRoots,
        List<string> images, Dictionary<(string, MapType), AssignedMap?> slots, Dictionary<(string, MapType), AssignmentIssue> ambiguous,
        List<AssignmentIssue> issues)
    {
        // One image per (surface, map, type): a surface that fills several channels of a type (Iray's
        // Glossy Layered Weight and Dual Lobe Specular Weight, say) uses its best-ranked channel.
        var perSurface = new Dictionary<(string Surface, string Map, MapType Type), (DufSurfaceImage Entry, int Rank, bool ByUdim)>();
        foreach (var entry in preset.Images)
        {
            if (keywords.TypeOfChannel(entry.Channels) is not { } type)
                continue;
            var map = route.MapForFigureGroup(entry.Surface) ?? route.MapForGraftGroup(entry.Surface);
            var byUdim = false;
            if (map is null && SourceMapKeywords.UdimOf(SourceMapKeywords.Words(Path.GetFileNameWithoutExtension(entry.ImagePath))) is { } tile)
            {
                map = route.MapForUdim(tile);
                byUdim = map is not null;
            }
            if (map is null)
                continue;
            var rank = keywords.ChannelRank(type, entry.Channels);
            var key = (entry.Surface, map, type);
            if (!perSurface.TryGetValue(key, out var best) || rank < best.Rank)
                perSurface[key] = (entry, rank, byUdim);
        }

        var uvSets = preset.Images.Select(i => i.UvSet).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (uvSets.Count > 0)
            issues.Add(new AssignmentIssue(AssignmentIssueKind.Note, null, null,
                $"The preset was made for UV set {string.Join(", ", uvSets)}.", []));

        var votes = new List<(string Map, MapType Type, string Surface, string Image, string? File, bool ByUdim)>();
        var resolved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var ((surface, map, type), (entry, _, byUdim)) in perSurface)
        {
            if (!resolved.TryGetValue(entry.ImagePath, out var file))
                resolved[entry.ImagePath] = file = DufMaterialPreset.Resolve(entry.ImagePath, libraryRoots, images);
            if (entry.Layered)
                issues.Add(new AssignmentIssue(AssignmentIssueKind.Note, map, type,
                    $"The preset's {Lower(type)} image on {surface} is layered; its base layer is used.", []));
            votes.Add((map, type, surface, entry.ImagePath, file, byUdim));
        }

        foreach (var group in votes.GroupBy(v => (v.Map, v.Type)))
        {
            var byImage = group.GroupBy(v => v.Image, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Image: g.Key, File: g.First().File, Surfaces: g.Select(v => v.Surface).ToList()))
                .OrderByDescending(g => g.Surfaces.Count).ToList();
            if (byImage.Count > 1 && byImage[0].Surfaces.Count == byImage[1].Surfaces.Count)
            {
                var tied = byImage.Where(g => g.Surfaces.Count == byImage[0].Surfaces.Count).ToList();
                slots.Remove(group.Key);
                ambiguous[group.Key] = new AssignmentIssue(AssignmentIssueKind.Ambiguous, group.Key.Map, group.Key.Type,
                    $"The preset puts {tied.Count} different {Lower(group.Key.Type)} images on the {group.Key.Map} map's surfaces; choose one.",
                    tied.Select(g => g.File ?? g.Image).ToList());
                continue;
            }

            var winner = byImage[0];
            // Placed only by the UDIM number in its name, from a preset that names its UV set: the number
            // follows that set's layout, which may not be this route's (a G8 base image on the G8.1
            // route, say). Ask instead of guessing.
            if (uvSets.Count > 0 && group.Where(v => string.Equals(v.Image, winner.Image, StringComparison.OrdinalIgnoreCase)).All(v => v.ByUdim))
            {
                slots.Remove(group.Key);
                ambiguous[group.Key] = new AssignmentIssue(AssignmentIssueKind.Ambiguous, group.Key.Map, group.Key.Type,
                    $"The preset (UV set {string.Join(", ", uvSets)}) places its {Lower(group.Key.Type)} image on the {group.Key.Map} map only by the tile number in its name; confirm it.",
                    [winner.File ?? winner.Image]);
                continue;
            }
            if (winner.File is null)
            {
                issues.Add(new AssignmentIssue(AssignmentIssueKind.PresetImageNotFound, group.Key.Map, group.Key.Type,
                    $"The preset's {Lower(group.Key.Type)} image for the {group.Key.Map} map ({Path.GetFileName(winner.Image)}) wasn't found"
                    + (slots.ContainsKey(group.Key) || ambiguous.ContainsKey(group.Key) ? "; the file name guess stays." : "."), []));
                continue;
            }
            slots[group.Key] = new AssignedMap(group.Key.Map, group.Key.Type, winner.File, AssignmentSource.Preset,
                "surfaces " + string.Join(", ", winner.Surfaces.Distinct(StringComparer.OrdinalIgnoreCase)));
            ambiguous.Remove(group.Key);
            if (byImage.Count > 1)
                issues.Add(new AssignmentIssue(AssignmentIssueKind.Note, group.Key.Map, group.Key.Type,
                    $"The preset also puts other {Lower(group.Key.Type)} images on surfaces of the {group.Key.Map} map; the one most surfaces use was taken.",
                    byImage.Skip(1).Select(g => g.File ?? g.Image).ToList()));
        }
    }

    private static void Overrides(List<string> maps, IReadOnlyList<SourceMapOverride> overrides,
        Dictionary<(string, MapType), AssignedMap?> slots, Dictionary<(string, MapType), AssignmentIssue> ambiguous, List<AssignmentIssue> issues)
    {
        foreach (var o in overrides)
        {
            var map = maps.FirstOrDefault(m => string.Equals(m, o.Map, StringComparison.OrdinalIgnoreCase));
            if (map is null)
            {
                issues.Add(new AssignmentIssue(AssignmentIssueKind.BadOverride, o.Map, o.Type,
                    $"This route has no {o.Map} map; its maps are {string.Join(", ", maps)}.", []));
                continue;
            }
            if (o.File is not null && !File.Exists(o.File))
            {
                issues.Add(new AssignmentIssue(AssignmentIssueKind.BadOverride, map, o.Type,
                    $"The {Lower(o.Type)} {map} image given ({Path.GetFileName(o.File)}) doesn't exist.", []));
                continue;
            }
            ambiguous.Remove((map, o.Type));
            slots[(map, o.Type)] = o.File is null ? null : new AssignedMap(map, o.Type, o.File, AssignmentSource.Override, "chosen by you");
        }
    }

    private static string Lower(MapType type) => type.ToString().ToLowerInvariant();
}
