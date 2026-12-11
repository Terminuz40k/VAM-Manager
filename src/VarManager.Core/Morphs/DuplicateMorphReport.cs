using System.Security.Cryptography;
using System.Text;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Shared;

namespace VarManager.Core.Morphs;

/// <summary>One copy of a morph in one installed package.</summary>
public sealed class MorphCopy
{
    internal MorphCopy(IndexRecord package, MorphInfo morph, bool preload)
    {
        Package = package;
        Morph = morph;
        Preload = preload;
    }

    public IndexRecord Package { get; }

    public MorphInfo Morph { get; }

    public string Path => Morph.Key;

    public string DisplayName => Morph.DisplayName;

    /// <summary>The package has preload morphs on, so VaM loads this copy at every startup.</summary>
    public bool Preload { get; }

    /// <summary>SHA-256 of the shape file (.vmb or .dsf); null when it wasn't needed or couldn't be read.</summary>
    public string? ContentHash { get; internal set; }

    /// <summary>SHA-256 over every file of the morph; equal means byte-identical. Null as <see cref="ContentHash"/>.</summary>
    public string? FullHash { get; internal set; }

    /// <summary>
    /// The original pack of this copy's content (see <see cref="DuplicateMorphFinder.OriginalRule"/>):
    /// this copy is the one to keep. In a group by name, each different content has its own original.
    /// </summary>
    public bool IsOriginal { get; internal set; }

    /// <summary>A byte-identical copy of an original in another package: de-bloat can remove it.</summary>
    public bool IsIdenticalCopy { get; internal set; }

    /// <summary>1, 2, 3…: which content this copy has within its group by name, in order of the originals; 0 when not compared.</summary>
    public int Variant { get; internal set; }
}

/// <summary>
/// One morph several installed packages hold: the same name, for the same figure (female and male are kept
/// apart), with a shape file of the same size. Another size is another morph that happens to share the name.
/// </summary>
public sealed class SameNameGroup
{
    internal SameNameGroup(string figure, string displayName, IReadOnlyList<MorphCopy> copies)
    {
        Figure = figure;
        DisplayName = displayName;
        Copies = copies;
    }

    /// <summary>
    /// "female/Thin Neck|800": figure, name and shape file size. Unique in the report and the same on every
    /// check; Health check stores it for ignored problems.
    /// </summary>
    public string Key => NameKey + "|" + ShapeSize.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"female/Thin Neck": what Health check stored up to version 0.9.13; it covers every size of the name.</summary>
    public string NameKey => Figure + "/" + DisplayName;

    public string Figure { get; }

    public string DisplayName { get; }

    /// <summary>Size in bytes of the shape file, the same for every copy.</summary>
    public long ShapeSize => Copies[0].Morph.Delta.Size;

    /// <summary>Every copy; each original first, followed by the copies of its content.</summary>
    public IReadOnlyList<MorphCopy> Copies { get; internal set; }

    /// <summary>How many different contents: 1 when every copy is byte-identical.</summary>
    public int Variants => Copies.Select(c => c.FullHash ?? c.Package.Path + "|" + c.Path).Distinct(StringComparer.Ordinal).Count();

    public bool AllIdentical => Variants == 1;

    /// <summary>How many packages hold it; versions of one package count once.</summary>
    public int Packages => DuplicateMorphFinder.CountPackages(Copies);
}

/// <summary>The same shape (byte-identical .vmb or .dsf) for the same figure under more than one name.</summary>
public sealed class SameContentGroup
{
    internal SameContentGroup(string figure, string contentHash, IReadOnlyList<MorphCopy> copies)
    {
        Figure = figure;
        ContentHash = contentHash;
        Copies = copies;
    }

    public string Figure { get; }

    public string ContentHash { get; }

    /// <summary>Every copy, the original first.</summary>
    public IReadOnlyList<MorphCopy> Copies { get; }

    /// <summary>How many packages hold it; versions of one package count once.</summary>
    public int Packages => DuplicateMorphFinder.CountPackages(Copies);

    public IReadOnlyList<string> Names => Copies.Select(c => c.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>An installed package with morphs: whether it preloads them, and what it adds to VaM's startup.</summary>
public sealed class MorphPackage
{
    internal MorphPackage(IndexRecord package, MorphPackageInfo info)
    {
        Package = package;
        Info = info;
    }

    public IndexRecord Package { get; }

    public MorphPackageInfo Info { get; }

    /// <summary>The package asks VaM to load its morphs at every startup.</summary>
    public bool Preload => Info.PreloadMorphs == true;

    public int Morphs => Info.Morphs.Count;

    public long MorphBytes => Info.Morphs.Sum(m => m.Size);

    /// <summary>Its morphs that another package also holds (<see cref="SameNameGroup"/>).</summary>
    public int DuplicateNames { get; internal set; }

    /// <summary>Its morphs that are byte-identical copies of an original in another package.</summary>
    public int IdenticalCopies { get; internal set; }

    /// <summary>What it adds at startup: its morphs when it preloads them, else nothing.</summary>
    public int StartupMorphs => Preload ? Morphs : 0;
}

/// <summary>The duplicate morph and startup load report (D18-2).</summary>
public sealed class DuplicateMorphReport
{
    public required IReadOnlyList<SameNameGroup> SameName { get; init; }

    public required IReadOnlyList<SameContentGroup> SameContent { get; init; }

    /// <summary>Every installed package with morphs: preloading ones first, most morphs first.</summary>
    public required IReadOnlyList<MorphPackage> Packages { get; init; }

    /// <summary>Packages that couldn't be opened, with why.</summary>
    public required IReadOnlyList<(IndexRecord Package, string Problem)> Problems { get; init; }

    public int TotalMorphs => Packages.Sum(p => p.Morphs);

    public int PreloadPackages => Packages.Count(p => p.Preload);

    public int PreloadMorphs => Packages.Sum(p => p.StartupMorphs);

    /// <summary>Same-name groups whose copies are all byte-identical.</summary>
    public int IdenticalGroups => SameName.Count(g => g.AllIdentical);

    /// <summary>Same-name groups with more than one content.</summary>
    public int DifferentContentGroups => SameName.Count(g => !g.AllIdentical);

    /// <summary>Copies beyond the first VaM lists under a name it already shows.</summary>
    public int ExtraCopies => SameName.Sum(g => g.Copies.Count - 1);

    /// <summary>
    /// Installed packages left out of the comparison because a newer version of the same package is installed
    /// (D18-7): versions of one package are not duplicates of each other.
    /// </summary>
    public IReadOnlyList<IndexRecord> OlderVersions { get; init; } = [];

    /// <summary>Package ids (Creator.Package) that other installed packages declare as a dependency.</summary>
    public IReadOnlySet<string> DependedOn { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Installed packages that hold a byte-identical copy of a morph whose original is in another
    /// package: what "Send identical copies to de-bloat" stages. Left out: a package that is the
    /// original of any morph anywhere in the report (by name or same shape), so the copies pointed at
    /// it are never removed twice, and a package other installed packages depend on (see
    /// <see cref="UsedByOthers"/>). <paramref name="groups"/> narrows it to some groups.
    /// </summary>
    public IReadOnlyList<IndexRecord> DebloatCandidates(IEnumerable<SameNameGroup>? groups = null) =>
        WithIdenticalCopies(groups).Where(p => !IsUsedByOthers(p)).ToList();

    /// <summary>Packages with identical copies that aren't sent because other installed packages depend on them.</summary>
    public IReadOnlyList<IndexRecord> UsedByOthers(IEnumerable<SameNameGroup>? groups = null) =>
        WithIdenticalCopies(groups).Where(IsUsedByOthers).ToList();

    private bool IsUsedByOthers(IndexRecord package) => package.PackageId is { } id && DependedOn.Contains(id);

    private List<IndexRecord> WithIdenticalCopies(IEnumerable<SameNameGroup>? groups)
    {
        // An original stays whole this round, whichever group it is the original of.
        var originals = SameName.SelectMany(g => g.Copies).Where(c => c.IsOriginal)
            .Concat(SameContent.Where(g => g.Copies.Count > 0).Select(g => g.Copies[0]))
            .Select(c => c.Package.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (groups ?? SameName).SelectMany(g => g.Copies)
            .Where(c => c.IsIdenticalCopy && !originals.Contains(c.Package.Path))
            .Select(c => c.Package)
            .DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>
/// Builds the duplicate morph report (D18-2) over the installed packages that have morphs: groups
/// morphs by the name VaM shows, per figure and shape file size, finds byte-identical copies, the same shape under
/// another name, and which packages preload their morphs. Reads lazily: only installed, readable
/// packages the index says have morphs are opened, and a file is hashed only when another copy has
/// a shape file of the same size for the same figure. Hashes go to the de-bloat cache (assethashes.json).
/// Changes nothing on disk except that cache.
/// </summary>
public sealed class DuplicateMorphFinder
{
    /// <summary>Shown in the app and in docs/SPEC.md: how the original pack is chosen.</summary>
    public const string OriginalRule =
        "The original pack is the copy to keep. Among the packages holding the same content it is the one other installed packages " +
        "depend on most; then the one whose creator matches the creator folder in the morph's path; then a package that isn't a look; " +
        "then the oldest file; then by name.";

    private readonly MorphScanner _scanner;
    private readonly AssetHashCache _hashes;

    public DuplicateMorphFinder(MorphScanner scanner, AssetHashCache hashes)
    {
        _scanner = scanner;
        _hashes = hashes;
    }

    /// <param name="isLook">Looks are original packs only when nothing else holds the content.</param>
    /// <param name="progress">Done and total, for the reading and then the comparing.</param>
    public DuplicateMorphReport Find(
        PackageIndex index,
        Func<IndexRecord, bool>? isLook = null,
        IProgress<MorphScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // Hashes learned before a cancel or a failure are kept, so the next check starts from them.
        try
        {
            return Build(index, isLook, progress, cancellationToken);
        }
        finally
        {
            _hashes.Save();
        }
    }

    private DuplicateMorphReport Build(
        PackageIndex index,
        Func<IndexRecord, bool>? isLook,
        IProgress<MorphScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var installed = index.In(PackageLocation.AddonPackages).Where(r => !r.Unreadable).ToList();
        var packages = installed.Where(r => r.Content is { Morphs: > 0 })
            .OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 1. Read each package's morphs and preload flag.
        var infos = new MorphPackageInfo[packages.Count];
        var done = 0;
        progress?.Report(new MorphScanProgress(MorphScanProgress.Reading, 0, packages.Count));
        Parallel.For(0, packages.Count, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Workers }, i =>
        {
            infos[i] = _scanner.Read(packages[i]);
            var n = Interlocked.Increment(ref done);
            if (n % 25 == 0 || n == packages.Count)
                progress?.Report(new MorphScanProgress(MorphScanProgress.Reading, n, packages.Count));
        });

        var problems = new List<(IndexRecord, string)>();
        var morphPackages = new List<MorphPackage>();
        var copies = new List<MorphCopy>();
        for (var i = 0; i < packages.Count; i++)
        {
            if (infos[i].Problem is { } problem)
            {
                problems.Add((packages[i], problem));
                continue;
            }
            var mp = new MorphPackage(packages[i], infos[i]);
            morphPackages.Add(mp);
            copies.AddRange(infos[i].Morphs.Select(m => new MorphCopy(packages[i], m, mp.Preload)));
        }

        // D18-7: several installed versions of one package are not duplicates of each other. A morph in an older
        // installed version is left out when the newest version has the same morph (same path, or same figure and
        // name); a morph only the older version has is still compared. The older packages stay in the package
        // list (startup load).
        var older = OlderVersions(morphPackages.Select(p => p.Package));
        var compared = copies.Where(c => !older.Contains(c.Package) || !NewestHasSameMorph(c, copies, older)).ToList();

        // 2. Same name: for the same figure, with a shape file of the same size (another size is another morph),
        // and held by more than one package (D18-7). Versions of one package count as one, and so do two files of
        // one version in two folders: Cleanup > Duplicates lists those.
        // Every one of these shares its figure and size with another copy, so that rule says what to hash.
        var byName = compared.GroupBy(c => (c.Morph.Figure, Name: c.DisplayName.ToLowerInvariant(), c.Morph.Delta.Size))
            .Where(g => CountPackages(g) > 1)
            .ToList();
        var toHash = new HashSet<MorphCopy>();
        foreach (var sameSize in compared.GroupBy(c => (c.Morph.Figure, c.Morph.Delta.Size)).Where(g => g.Count() > 1))
            toHash.UnionWith(sameSize);
        HashCopies(toHash, progress, cancellationToken);

        // 3. Who depends on whom, for the original rule.
        var dependents = Dependents(installed);
        var original = OriginalOrder(dependents, isLook);

        // 4. Same name: each content's original first, then its copies.
        var sameName = new List<SameNameGroup>();
        foreach (var group in byName)
        {
            var variants = group.GroupBy(c => c.FullHash ?? c.Package.Path + "|" + c.Path, StringComparer.Ordinal)
                .Select(v => v.OrderBy(c => c, original).ToList())
                .OrderBy(v => v[0], original)
                .ToList();
            var ordered = new List<MorphCopy>();
            for (var v = 0; v < variants.Count; v++)
            {
                var list = variants[v];
                list[0].IsOriginal = true;
                foreach (var copy in list)
                {
                    copy.Variant = v + 1;
                    // A copy in a different version of the original's package isn't something de-bloat repoints.
                    if (copy != list[0] && copy.FullHash is not null && !SamePackage(copy.Package, list[0].Package))
                        copy.IsIdenticalCopy = true;
                }
                ordered.AddRange(list);
            }
            var first = ordered[0];
            sameName.Add(new SameNameGroup(first.Morph.Figure, first.DisplayName, ordered));
        }

        // 5. Same shape for the same figure, different names. One package may hold both names, but a morph that was
        // only renamed between two versions of a package isn't listed.
        var sameContent = compared.Where(c => c.ContentHash is not null)
            .GroupBy(c => (c.Morph.Figure, Hash: c.ContentHash!))
            .Where(g => CountNames(g) > 1 && (CountPackages(g) > 1 || g.GroupBy(c => c.Package.Path, StringComparer.OrdinalIgnoreCase).Any(p => CountNames(p) > 1)))
            .Select(g => new SameContentGroup(g.Key.Figure, g.Key.Hash, g.OrderBy(c => c, original).ToList()))
            .OrderBy(g => g.Copies[0].DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var duplicated = byName.SelectMany(g => g).ToHashSet();
        var perPackage = copies.ToLookup(c => c.Package.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var mp in morphPackages)
        {
            mp.DuplicateNames = perPackage[mp.Package.Path].Count(duplicated.Contains);
            mp.IdenticalCopies = perPackage[mp.Package.Path].Count(c => c.IsIdenticalCopy);
        }

        return new DuplicateMorphReport
        {
            SameName = sameName
                .OrderByDescending(g => g.Copies.Count)
                .ThenBy(g => g.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.Figure, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.ShapeSize)
                .ToList(),
            SameContent = sameContent,
            Packages = morphPackages
                .OrderByDescending(p => p.StartupMorphs)
                .ThenByDescending(p => p.Preload ? p.MorphBytes : 0)
                .ThenByDescending(p => p.Morphs)
                .ThenBy(p => p.Package.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Problems = problems,
            OlderVersions = older.OrderBy(r => r.FullName ?? r.Path, StringComparer.OrdinalIgnoreCase).ToList(),
            DependedOn = dependents.Where(d => d.Value > 0).Select(d => d.Key).ToHashSet(StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>
    /// D18-7: the packages a newer installed version of the same package (Creator.Package) replaces. A package
    /// without a parsed id or version is never left out. Two files of the same version (a duplicate in two folders)
    /// are both kept; together they count as one package.
    /// </summary>
    internal static HashSet<IndexRecord> OlderVersions(IEnumerable<IndexRecord> packages)
    {
        var older = new HashSet<IndexRecord>();
        foreach (var group in packages.Where(p => p.PackageId is not null && p.Version is not null)
                     .GroupBy(p => p.PackageId!, StringComparer.OrdinalIgnoreCase))
        {
            var newest = group.Max(p => p.Version!.Value);
            older.UnionWith(group.Where(p => p.Version!.Value < newest));
        }
        return older;
    }

    private static bool NewestHasSameMorph(MorphCopy copy, List<MorphCopy> copies, HashSet<IndexRecord> older) =>
        copies.Any(c => !older.Contains(c.Package)
            && string.Equals(c.Package.PackageId, copy.Package.PackageId, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(c.Morph.Key, copy.Morph.Key, StringComparison.OrdinalIgnoreCase)
                || (string.Equals(c.Morph.Figure, copy.Morph.Figure, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.DisplayName, copy.DisplayName, StringComparison.OrdinalIgnoreCase))));

    /// <summary>Different packages by Creator.Package, whatever the version or folder; by path for a file without a parsed id.</summary>
    internal static int CountPackages(IEnumerable<MorphCopy> copies) =>
        copies.Select(c => c.Package.PackageId ?? c.Package.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    private static int CountNames(IEnumerable<MorphCopy> copies) =>
        copies.Select(c => c.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    private static int Workers => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    private static bool SamePackage(IndexRecord a, IndexRecord b) =>
        a.PackageId is { } id && string.Equals(id, b.PackageId, StringComparison.OrdinalIgnoreCase);

    private void HashCopies(HashSet<MorphCopy> copies, IProgress<MorphScanProgress>? progress, CancellationToken cancellationToken)
    {
        var perPackage = copies.GroupBy(c => c.Package).ToList();
        var done = 0;
        progress?.Report(new MorphScanProgress(MorphScanProgress.Comparing, 0, perPackage.Count));
        Parallel.ForEach(perPackage, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Workers }, group =>
        {
            IReadOnlyDictionary<string, string> hashes;
            try
            {
                hashes = _hashes.HashMany(group.Key, group.SelectMany(c => c.Morph.Files.Select(f => f.Path)), cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                hashes = new Dictionary<string, string>();
            }
            foreach (var copy in group)
            {
                if (!copy.Morph.Files.All(f => hashes.ContainsKey(f.Path)))
                    continue;
                copy.ContentHash = hashes[copy.Morph.Delta.Path];
                copy.FullHash = Combine(copy.Morph.Files.Select(f => System.IO.Path.GetExtension(f.Path).ToLowerInvariant() + ":" + hashes[f.Path]));
            }
            var n = Interlocked.Increment(ref done);
            if (n % 25 == 0 || n == perPackage.Count)
                progress?.Report(new MorphScanProgress(MorphScanProgress.Comparing, n, perPackage.Count));
        });
    }

    private static string Combine(IEnumerable<string> parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts.Order(StringComparer.Ordinal))))).ToLowerInvariant();

    /// <summary>How many installed packages declare each package id as a direct dependency.</summary>
    private static Dictionary<string, int> Dependents(IReadOnlyList<IndexRecord> installed)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in installed)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dependency in record.Dependencies)
            {
                if (PackageReference.TryParse(dependency, out var reference, out _) && !string.Equals(reference.PackageId, record.PackageId, StringComparison.OrdinalIgnoreCase))
                    ids.Add(reference.PackageId);
            }
            foreach (var id in ids)
                counts[id] = counts.GetValueOrDefault(id) + 1;
        }
        return counts;
    }

    /// <summary>Sorts copies so the original pack comes first (<see cref="OriginalRule"/>).</summary>
    internal static IComparer<MorphCopy> OriginalOrder(IReadOnlyDictionary<string, int> dependents, Func<IndexRecord, bool>? isLook) =>
        Comparer<MorphCopy>.Create((a, b) =>
        {
            int Dependents(MorphCopy c) => c.Package.PackageId is { } id ? dependents.GetValueOrDefault(id) : 0;
            var result = Dependents(b).CompareTo(Dependents(a));
            if (result != 0)
                return result;
            result = CreatorFolderMatches(b).CompareTo(CreatorFolderMatches(a));
            if (result != 0)
                return result;
            result = (isLook?.Invoke(a.Package) ?? false).CompareTo(isLook?.Invoke(b.Package) ?? false);
            if (result != 0)
                return result;
            result = a.Package.ModifiedUtc.CompareTo(b.Package.ModifiedUtc);
            if (result != 0)
                return result;
            result = StringComparer.OrdinalIgnoreCase.Compare(a.Package.FullName ?? a.Package.Path, b.Package.FullName ?? b.Package.Path);
            if (result != 0)
                return result;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
        });

    /// <summary>"Custom/Atom/Person/Morphs/female/Gale/Neck.vmi" in a package by Gale.</summary>
    private static bool CreatorFolderMatches(MorphCopy copy)
    {
        var parts = copy.Path.Split('/');
        return copy.Package.Creator is { } creator && parts.Length > 6 && string.Equals(parts[5], creator, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Where the report is: reading packages, then comparing copies.</summary>
public readonly record struct MorphScanProgress(int Phase, int Done, int Total)
{
    public const int Reading = 0;
    public const int Comparing = 1;
}
