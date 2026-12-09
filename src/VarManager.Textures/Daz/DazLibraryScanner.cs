using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VarManager.Textures.Daz;

/// <summary>One file a converter route needs, as a path suffix (SPEC 15.2), with the product that installs it.</summary>
/// <param name="Library">Optional, display only: the folder the product installs it in (<c>data\DAZ 3D\...</c>), for a pattern that doesn't start at a top folder. Matching never uses it.</param>
public sealed record DazRequiredFile(string Path, string Product, string? Library = null);

/// <summary>A converter route and the files it needs (SPEC 15.2), read from <c>daz-requirements.json</c>.</summary>
public sealed record DazRoute(string Id, string Name, IReadOnlyList<string> Requires, IReadOnlyList<DazRequiredFile> Files);

/// <summary>Whether one required file was found, and where.</summary>
public sealed record DazFileStatus(DazRequiredFile File, string? FoundAt)
{
    public bool Found => FoundAt is not null;
}

/// <summary>Whether a route can run: all its files found and every route it builds on available.</summary>
public sealed record DazRouteStatus(DazRoute Route, IReadOnlyList<DazFileStatus> Files, IReadOnlyList<string> MissingRoutes)
{
    public bool Available => MissingRoutes.Count == 0 && Files.All(f => f.Found);

    /// <summary>The products to install for this route's own missing files, each named once.</summary>
    public IReadOnlyList<string> MissingProducts =>
        Files.Where(f => !f.Found).Select(f => f.File.Product).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>One line for the user: "available", or the products and routes still missing.</summary>
    public string Describe()
    {
        if (Available)
            return $"{Route.Name}: available";
        var needs = MissingProducts.Concat(MissingRoutes.Select(r => $"the {r} files"));
        return $"{Route.Name}: missing {string.Join("; ", needs)}";
    }
}

/// <summary>A G2F UV set found in the library: <c>Name</c> is its path below <c>UV Sets/</c> without the extension.</summary>
public sealed record DazUvSet(string Name, string Path);

/// <summary>What <see cref="DazLibraryScanner.Scan"/> found in a DAZ library.</summary>
public sealed class DazLibraryScan
{
    internal DazLibraryScan(IReadOnlyList<string> roots, int dsfCount, IReadOnlyList<DazRouteStatus> routes, IReadOnlyList<DazUvSet> g2fUvSets)
    {
        Roots = roots;
        DsfCount = dsfCount;
        Routes = routes;
        G2fUvSets = g2fUvSets;
    }

    /// <summary>The folders scanned, in the order they were searched: a file in an earlier one wins.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>How many .dsf files the scan looked at (morph folders are skipped).</summary>
    public int DsfCount { get; }

    public IReadOnlyList<DazRouteStatus> Routes { get; }

    /// <summary>Every UV set for the G2F figure, sorted by name.</summary>
    public IReadOnlyList<DazUvSet> G2fUvSets { get; }

    public DazRouteStatus? Route(string id) => Routes.FirstOrDefault(r => string.Equals(r.Route.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every file of every route, found or missing, each path once.</summary>
    public IReadOnlyList<DazFileStatus> Files =>
        Routes.SelectMany(r => r.Files).DistinctBy(f => f.File.Path, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A short report: one line per route, then the G2F UV sets.</summary>
    public string Summary()
    {
        var lines = new List<string>();
        lines.AddRange(Routes.Select(r => r.Describe()));
        lines.Add(G2fUvSets.Count == 0
            ? "G2F UV sets: none found"
            : $"G2F UV sets: {string.Join(", ", G2fUvSets.Select(u => u.Name))}");
        return string.Join(Environment.NewLine, lines);
    }
}

/// <summary>
/// Finds the DAZ figure and UV set files Phase 2 needs in the user's DAZ library (T2-2, SPEC 15.2).
/// Read-only: it lists folders and never opens or writes a file in the library.
/// </summary>
public static class DazLibraryScanner
{
    /// <summary>Folders that hold thousands of files Phase 2 never needs; skipping them keeps a real library scan fast.</summary>
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "Morphs", "Runtime", "Projection Templates" };

    private const string G2fUvSetsMarker = "/Genesis 2/Female/UV Sets/";

    private static readonly Lazy<IReadOnlyList<DazRoute>> DefaultRoutes = new(LoadDefaultRoutes);

    /// <summary>The routes from the embedded <c>daz-requirements.json</c>.</summary>
    public static IReadOnlyList<DazRoute> Routes => DefaultRoutes.Value;

    /// <summary>
    /// Scans <paramref name="root"/> (the library folder; its <c>data</c> folder when it has one) for
    /// .dsf files and matches them against <paramref name="routes"/> (default: <see cref="Routes"/>).
    /// </summary>
    public static DazLibraryScan Scan(string root, IReadOnlyList<DazRoute>? routes = null, CancellationToken ct = default) =>
        Scan([root], routes, ct);

    /// <summary>
    /// Scans several folders, such as the app's drop-in folder (<see cref="DazDropFolder"/>) and the
    /// user's DAZ library. A file found in an earlier folder wins. Folders that don't exist are skipped.
    /// A root with a <c>data</c> folder is scanned only inside it (a real library's People and Props
    /// trees are huge), except the roots in <paramref name="wholeRoots"/>: the app's DAZ files folder
    /// has its own folders at the top and may also get a whole data folder copied in, so both are
    /// scanned there, data first and only once.
    /// </summary>
    /// <param name="wholeRoots">Roots (of <paramref name="roots"/>) to scan whole even with a data folder: the DAZ files folder.</param>
    public static DazLibraryScan Scan(IReadOnlyList<string> roots, IReadOnlyList<DazRoute>? routes = null, CancellationToken ct = default,
        IReadOnlyCollection<string>? wholeRoots = null)
    {
        routes ??= Routes;
        var files = new List<string>();
        var normalized = new List<string>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
                continue;
            var data = Path.Combine(root, "data");
            var whole = wholeRoots?.Any(w => SamePath(w, root)) == true;
            string[] starts = !Directory.Exists(data) ? [root] : whole ? [data, root] : [data];
            foreach (var start in starts)
            {
                var found = new List<string>();
                Collect(start, found, ct, skip: starts.Length > 1 && start == root ? data : null);
                found.Sort(StringComparer.OrdinalIgnoreCase);
                files.AddRange(found);
                // Paths with '/' separators, so patterns and markers work the same everywhere.
                normalized.AddRange(found.Select(f => "/" + Path.GetRelativePath(start, f).Replace('\\', '/')));
            }
        }

        var statusById = new Dictionary<string, DazRouteStatus>(StringComparer.OrdinalIgnoreCase);
        var result = new List<DazRouteStatus>();
        foreach (var route in routes)
        {
            var fileStatus = route.Files
                .Select(req => new DazFileStatus(req, FindIndex(normalized, req.Path) is var i and >= 0 ? files[i] : null))
                .ToList();
            var missingRoutes = route.Requires
                .Where(id => !statusById.TryGetValue(id, out var dep) || !dep.Available)
                .Select(id => statusById.TryGetValue(id, out var dep) ? dep.Route.Name : id)
                .ToList();
            var status = new DazRouteStatus(route, fileStatus, missingRoutes);
            statusById[route.Id] = status;
            result.Add(status);
        }

        var uvSets = new List<DazUvSet>();
        for (var i = 0; i < normalized.Count; i++)
        {
            var at = normalized[i].IndexOf(G2fUvSetsMarker, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                continue;
            var name = normalized[i][(at + G2fUvSetsMarker.Length)..];
            uvSets.Add(new DazUvSet(name[..^".dsf".Length], files[i]));
        }
        // Files are in search order, so the first of two same-named UV sets (two folders) wins, every time.
        var distinct = uvSets.DistinctBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ToList();

        return new DazLibraryScan(roots, files.Count, result, distinct);
    }

    /// <summary>Reads routes from a requirements JSON document (the format of <c>daz-requirements.json</c>).</summary>
    public static IReadOnlyList<DazRoute> ParseRoutes(string json)
    {
        var doc = JsonSerializer.Deserialize<RequirementsDto>(json, JsonOptions)
            ?? throw new InvalidDataException("The DAZ requirements file is empty.");
        if (doc.SchemaVersion != 1)
            throw new InvalidDataException($"Unknown DAZ requirements schemaVersion {doc.SchemaVersion}.");
        return (doc.Routes ?? []).Select(r => new DazRoute(
            r.Id ?? throw new InvalidDataException("A route has no id."),
            r.Name ?? r.Id,
            r.Requires ?? [],
            (r.Files ?? []).Select(f => new DazRequiredFile(
                f.Path ?? throw new InvalidDataException($"A file of route {r.Id} has no path."),
                f.Product ?? "",
                string.IsNullOrWhiteSpace(f.Library) ? null : f.Library)).ToList())).ToList();
    }

    /// <summary>
    /// True when <paramref name="path"/> (with '/' separators) ends with <paramref name="pattern"/>,
    /// compared segment by segment, case-insensitively; '*' in a pattern segment matches any characters.
    /// </summary>
    public static bool MatchesSuffix(string path, string pattern)
    {
        var pathParts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var patternParts = pattern.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (patternParts.Length == 0 || patternParts.Length > pathParts.Length)
            return false;
        var offset = pathParts.Length - patternParts.Length;
        for (var i = 0; i < patternParts.Length; i++)
        {
            if (!SegmentMatches(pathParts[offset + i], patternParts[i]))
                return false;
        }
        return true;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static int FindIndex(List<string> normalized, string pattern)
    {
        for (var i = 0; i < normalized.Count; i++)
        {
            if (MatchesSuffix(normalized[i], pattern))
                return i;
        }
        return -1;
    }

    private static bool SegmentMatches(string segment, string pattern)
    {
        if (!pattern.Contains('*'))
            return string.Equals(segment, pattern, StringComparison.OrdinalIgnoreCase);

        var pieces = pattern.Split('*');
        if (!segment.StartsWith(pieces[0], StringComparison.OrdinalIgnoreCase))
            return false;
        var pos = pieces[0].Length;
        for (var i = 1; i < pieces.Length - 1; i++)
        {
            var at = segment.IndexOf(pieces[i], pos, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return false;
            pos = at + pieces[i].Length;
        }
        var last = pieces[^1];
        return segment.Length - pos >= last.Length && segment.EndsWith(last, StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="skip">A folder below <paramref name="folder"/> not to go into (one scanned already), or null.</param>
    private static void Collect(string folder, List<string> files, CancellationToken ct, string? skip = null)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint };
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();
            try
            {
                files.AddRange(Directory.EnumerateFiles(current, "*.dsf", options));
                foreach (var sub in Directory.EnumerateDirectories(current, "*", options))
                {
                    if (!SkippedFolders.Contains(Path.GetFileName(sub)) && (skip is null || !string.Equals(Path.GetFullPath(sub), Path.GetFullPath(skip), StringComparison.OrdinalIgnoreCase)))
                        pending.Push(sub);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that vanished or can't be listed is skipped; the report then shows what's missing.
            }
        }
    }

    private static IReadOnlyList<DazRoute> LoadDefaultRoutes()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("daz-requirements.json", StringComparison.OrdinalIgnoreCase));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return ParseRoutes(reader.ReadToEnd());
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private sealed class RequirementsDto
    {
        public int SchemaVersion { get; set; }
        public List<RouteDto>? Routes { get; set; }
    }

    private sealed class RouteDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public List<string>? Requires { get; set; }
        public List<FileDto>? Files { get; set; }
    }

    private sealed class FileDto
    {
        public string? Path { get; set; }
        public string? Product { get; set; }
        public string? Library { get; set; }
    }
}
