using VarManager.Core.Cleanup;
using VarManager.Core.Index;
using VarManager.Core.Morphs;
using VarManager.Core.OwnContent;
using VarManager.Core.Security;
using VarManager.Core.Strip;

namespace VarManager.Core.Health;

/// <summary>The kinds of problem the health check (D18-5) lists, in the order the screen shows them.</summary>
public static class HealthProblemTypes
{
    public const string MissingDependency = "missing-dependency";
    public const string Unreadable = "unreadable";
    public const string Duplicate = "duplicate";
    public const string OldVersion = "old-version";
    public const string Security = "security";
    public const string Bloat = "bloat";
    public const string DuplicateMorph = "duplicate-morph";
    public const string PreloadMorphs = "preload-morphs";
    public const string Note = "note";

    public static IReadOnlyList<string> All { get; } =
        [MissingDependency, Unreadable, Duplicate, OldVersion, Security, Bloat, DuplicateMorph, PreloadMorphs, Note];

    /// <summary>
    /// The problems of a package itself that are cheap to find from the index alone (U2-2): no morph check,
    /// no bloat check, no own content. The Library's Needs review card counts these. Old versions and
    /// de-bloat are suggestions rather than problems, notes are your own to-dos, and the morph groups need
    /// the duplicate morph check, which reads every package; those stay on the Health check screen.
    /// </summary>
    public static IReadOnlyList<string> PerPackage { get; } = [MissingDependency, Unreadable, Duplicate, Security];

    public static string Title(string type) => type switch
    {
        MissingDependency => "Missing dependencies",
        Unreadable => "Unreadable packages",
        Duplicate => "Duplicates",
        OldVersion => "Old versions",
        Security => "Security warnings",
        Bloat => "Can be de-bloated",
        DuplicateMorph => "Duplicate morphs",
        PreloadMorphs => "Preload morphs at startup",
        Note => "Packages with notes",
        _ => type,
    };

    /// <summary>One line under the group's title: what it lists and where it comes from.</summary>
    public static string Description(string type) => type switch
    {
        MissingDependency => "References installed packages need that nothing in AddonPackages satisfies. VaM marks those packages red. (Missing dependencies screen)",
        Unreadable => "Packages that couldn't be opened as a zip or whose meta.json couldn't be read.",
        Duplicate => "The same package installed more than once; VaM reports these at startup. (Cleanup › Duplicates)",
        OldVersion => "Older versions with a newer one installed that nothing references exactly. (Cleanup › Old versions)",
        Security => "Installed packages whose plugin code the security scan flagged. (Tools › Security scan)",
        Bloat => "Installed looks that bundle items whose original package is installed. (Looks › Can be de-bloated)",
        DuplicateMorph => "The same morph (name, figure and file size) in several installed packages, so VaM lists it more than once. (Tools › Duplicate morphs)",
        PreloadMorphs => "Installed packages that load all their morphs at every startup. (Tools › Duplicate morphs)",
        Note => "Packages you wrote a note on, in case the note is a to-do.",
        _ => "",
    };

    /// <summary>True for groups whose total size means something (space the packages take).</summary>
    public static bool HasSize(string type) => type is Unreadable or Duplicate or OldVersion;
}

/// <summary>
/// The existing feature a problem's Fix button stages (D18-5). The app maps each to the staging
/// code that feature already uses; the health check never plans file changes itself.
/// </summary>
public static class HealthFixKinds
{
    /// <summary>Restore from archive (D4-3) of <see cref="HealthProblem.FixTargets"/>.</summary>
    public const string Restore = "restore";

    /// <summary>Bulk strip (D11-4) of the <see cref="MissingDependency"/> in <see cref="HealthProblem.Subject"/>.</summary>
    public const string StripDependency = "strip-dependency";

    /// <summary>Delete (R1-3): moves <see cref="HealthProblem.FixTargets"/> to the To be deleted folder.</summary>
    public const string MoveToBeDeleted = "to-be-deleted";

    /// <summary>Remove duplicate extras (D9-5) of the <see cref="DuplicateGroup"/> in <see cref="HealthProblem.Subject"/>.</summary>
    public const string RemoveDuplicates = "remove-duplicates";

    /// <summary>Disable (D8-1) of <see cref="HealthProblem.FixTargets"/>, as Cleanup's old versions do.</summary>
    public const string Disable = "disable";

    /// <summary>Strip flagged code (U1-5) from <see cref="HealthProblem.FixTargets"/>.</summary>
    public const string StripCode = "strip-code";

    /// <summary>De-bloat (D12) of <see cref="HealthProblem.FixTargets"/>, through DebloatHold.</summary>
    public const string Debloat = "debloat";

    /// <summary>The button's label.</summary>
    public static string Label(string? kind, int targets = 1) => kind switch
    {
        Restore => "Restore from archive",
        StripDependency => "Strip it",
        MoveToBeDeleted => "Move to To be deleted",
        RemoveDuplicates => "Remove extras",
        Disable => "Archive",
        StripCode => "Strip flagged code",
        Debloat => targets > 1 ? $"De-bloat {targets:N0} packages" : "De-bloat",
        _ => "",
    };
}

/// <summary>One line of the health check: a problem, the packages it is about, and the fix if one exists.</summary>
public sealed class HealthProblem
{
    public HealthProblem(string type, string subjectKey, string title, string detail)
    {
        Type = type;
        SubjectKey = subjectKey;
        Title = title;
        Detail = detail;
    }

    public string Type { get; }

    /// <summary>What the problem is about, within its type: a full name, a reference, a package id.</summary>
    public string SubjectKey { get; }

    /// <summary>The key stored in user.json when the problem is ignored: "type|subject".</summary>
    public string Key => HealthCheck.KeyOf(Type, SubjectKey);

    /// <summary>
    /// The key an earlier version stored for this problem, when that differs: it still hides it. It may cover
    /// several problems (a morph name without its size, D18-7).
    /// </summary>
    public string? OlderKey { get; init; }

    /// <summary>Whether the stored ignore list hides this problem, by its own key or the older one.</summary>
    public bool IsIn(IReadOnlySet<string> ignored) => ignored.Contains(Key) || (OlderKey is not null && ignored.Contains(OlderKey));

    public string Title { get; }

    public string Detail { get; }

    /// <summary>Bytes the problem's packages take, for the groups where that matters; null otherwise.</summary>
    public long? Size { get; init; }

    /// <summary>The packages the problem is about; the first one opens in the Library.</summary>
    public IReadOnlyList<IndexRecord> Packages { get; init; } = [];

    /// <summary>The existing feature that fixes it (<see cref="HealthFixKinds"/>); null when nothing does.</summary>
    public string? FixKind { get; init; }

    /// <summary>The packages the fix works on, for fixes that take packages.</summary>
    public IReadOnlyList<IndexRecord> FixTargets { get; init; } = [];

    /// <summary>The feature's own item, for fixes that take one (a missing dependency, a duplicate group, a morph group).</summary>
    public object? Subject { get; init; }

    /// <summary>Why there is no fix button, or what the fix does; empty when nothing needs saying.</summary>
    public string FixNote { get; init; } = "";

    public bool CanFix => FixKind is not null;

    /// <summary>Marked "ignore" (stored in user.json): hidden unless the screen shows ignored problems.</summary>
    public bool IsIgnored { get; init; }

    public HealthProblem WithIgnored(bool ignored) => ignored == IsIgnored ? this : new HealthProblem(Type, SubjectKey, Title, Detail)
    {
        OlderKey = OlderKey,
        Size = Size,
        Packages = Packages,
        FixKind = FixKind,
        FixTargets = FixTargets,
        Subject = Subject,
        FixNote = FixNote,
        IsIgnored = ignored,
    };
}

/// <summary>Every problem of one type.</summary>
public sealed class HealthGroup
{
    public HealthGroup(string type, IReadOnlyList<HealthProblem> problems, bool wasChecked = true)
    {
        Type = type;
        All = problems;
        WasChecked = wasChecked;
    }

    public string Type { get; }

    public string Title => HealthProblemTypes.Title(Type);

    public string Description => HealthProblemTypes.Description(Type);

    /// <summary>False when the source wasn't checked this run (the morph check was cancelled or failed, the bloat check hasn't finished).</summary>
    public bool WasChecked { get; }

    /// <summary>Every problem, ignored ones included.</summary>
    public IReadOnlyList<HealthProblem> All { get; }

    /// <summary>The problems not ignored: the to-do list.</summary>
    public IReadOnlyList<HealthProblem> Shown => All.Where(p => !p.IsIgnored).ToList();

    public IReadOnlyList<HealthProblem> Ignored => All.Where(p => p.IsIgnored).ToList();

    public int Count => All.Count(p => !p.IsIgnored);

    public int IgnoredCount => All.Count(p => p.IsIgnored);

    public bool HasSize => HealthProblemTypes.HasSize(Type);

    /// <summary>Total size of the shown problems, for groups where size matters; null otherwise.</summary>
    public long? TotalSize => HasSize ? Shown.Sum(p => p.Size ?? 0) : null;

    public HealthGroup WithIgnored(IReadOnlySet<string> ignored) =>
        new(Type, All.Select(p => p.WithIgnored(p.IsIn(ignored))).ToList(), WasChecked);
}

/// <summary>One run of the health check: every group, in screen order, and when it ran.</summary>
public sealed class HealthReport
{
    public HealthReport(DateTimeOffset ranAt, IReadOnlyList<HealthGroup> groups)
    {
        RanAt = ranAt;
        Groups = groups;
    }

    public DateTimeOffset RanAt { get; }

    public IReadOnlyList<HealthGroup> Groups { get; }

    public HealthGroup? Group(string type) => Groups.FirstOrDefault(g => g.Type == type);

    /// <summary>Problems to look at (ignored ones left out).</summary>
    public int Total => Groups.Sum(g => g.Count);

    public int IgnoredTotal => Groups.Sum(g => g.IgnoredCount);

    /// <summary>Groups with at least one problem to look at.</summary>
    public int GroupsWithProblems => Groups.Count(g => g.Count > 0);

    public int Fixable => Groups.Sum(g => g.Shown.Count(p => p.CanFix));

    /// <summary>The same report with the ignore marks taken from <paramref name="ignored"/>.</summary>
    public HealthReport WithIgnored(IReadOnlySet<string> ignored) => new(RanAt, Groups.Select(g => g.WithIgnored(ignored)).ToList());
}

/// <summary>What the health check reads: all of it is what the app already has.</summary>
public sealed class HealthInputs
{
    public required PackageIndex Index { get; init; }

    /// <summary>Your own scenes and presets: their exact references keep old versions (D9-3).</summary>
    public OwnContentIndex? Own { get; init; }

    /// <summary>Looks by the heuristic with your overrides (D6-1).</summary>
    public Func<IndexRecord, bool> IsLook { get; init; } = _ => false;

    /// <summary>Bundled items with an identical original installed, per look (D14-8); null while that check hasn't finished.</summary>
    public Func<IndexRecord, int>? BundledOriginals { get; init; }

    /// <summary>Looks whose de-bloat badge you switched off (D14-8, user.json).</summary>
    public Func<IndexRecord, bool>? BundleAccepted { get; init; }

    /// <summary>The note that shows on a package version (D16-2); null when none.</summary>
    public Func<IndexRecord, string?>? Note { get; init; }

    /// <summary>The duplicate morph report (D18-2); null when the morph check didn't run.</summary>
    public DuplicateMorphReport? Morphs { get; init; }

    /// <summary>Keys of problems marked "ignore" (user.json).</summary>
    public IReadOnlySet<string> Ignored { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The dependency graph of <see cref="Index"/>, when the caller already has one; null builds it.</summary>
    public DependencyGraph? Graph { get; init; }
}

/// <summary>
/// Library health check (D18-5): one on-demand run that gathers what the app's features already find
/// into one to-do list, grouped by problem type. Every finding comes from the feature that owns it
/// (dependency graph, scan, Cleanup, security scan, bloat check, duplicate morph report, notes), and
/// each fix is that feature's own staging, named by <see cref="HealthFixKinds"/>. Reads only; stages nothing.
/// </summary>
public static class HealthCheck
{
    /// <summary>"type|subject", the form stored in user.json for an ignored problem.</summary>
    public static string KeyOf(string type, string subject) => type + "|" + subject;

    public static HealthReport Gather(HealthInputs inputs, DateTimeOffset ranAt) => Gather(inputs, ranAt, HealthProblemTypes.All);

    /// <summary>
    /// Only the groups of <paramref name="types"/>, in screen order; the others aren't gathered at all,
    /// so leaving out old versions skips the Cleanup analysis.
    /// </summary>
    public static HealthReport Gather(HealthInputs inputs, DateTimeOffset ranAt, IReadOnlyCollection<string> types)
    {
        var index = inputs.Index;
        CleanupAnalyzer? cleanup = null;
        var groups = new List<HealthGroup>();
        foreach (var type in HealthProblemTypes.All.Where(types.Contains))
        {
            groups.Add(type switch
            {
                HealthProblemTypes.MissingDependency => new(type, Missing(inputs.Graph ?? new DependencyGraph(index))),
                HealthProblemTypes.Unreadable => new(type, Unreadable(index)),
                HealthProblemTypes.Duplicate => new(type, Duplicates(CleanupAnalyzer.DuplicatesIn(index))),
                HealthProblemTypes.OldVersion => new(type, OldVersions(cleanup ??= new CleanupAnalyzer(index, inputs.Own))),
                HealthProblemTypes.Security => new(type, Security(index)),
                HealthProblemTypes.Bloat => new(type, Bloat(index, inputs), inputs.BundledOriginals is not null),
                HealthProblemTypes.DuplicateMorph => new(type, inputs.Morphs is { } m ? DuplicateMorphs(m) : [], inputs.Morphs is not null),
                HealthProblemTypes.PreloadMorphs => new(type, inputs.Morphs is { } p ? Preload(p) : [], inputs.Morphs is not null),
                _ => new(type, Notes(index, inputs.Note)),
            });
        }
        return new HealthReport(ranAt, groups).WithIgnored(inputs.Ignored);
    }

    /// <summary>
    /// The packages with a problem of the <see cref="HealthProblemTypes.PerPackage"/> types that isn't ignored
    /// (U2-2's Needs review card), by path: the packages each problem is about, as the Health check lists them,
    /// each with its problem types in screen order, so the Library can say why.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> PackagesNeedingReview(HealthInputs inputs)
    {
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Gather(inputs, DateTimeOffset.MinValue, HealthProblemTypes.PerPackage).Groups)
        {
            foreach (var record in group.Shown.SelectMany(p => p.Packages))
            {
                if (!found.TryGetValue(record.Path, out var types))
                    found[record.Path] = types = [];
                if (!types.Contains(group.Type))
                    types.Add(group.Type);
            }
        }
        return found.ToDictionary(e => e.Key, e => (IReadOnlyList<string>)e.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static string Name(IndexRecord record) => record.FullName ?? Path.GetFileName(record.Path);

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    private static List<HealthProblem> Missing(DependencyGraph graph) =>
        graph.MissingReport().Select(missing =>
        {
            var needers = missing.NeededBy.OrderBy(Name, StringComparer.OrdinalIgnoreCase).ToList();
            var detail = $"Needed by {Plural(needers.Count, "package", "packages")}: {string.Join(", ", needers.Take(3).Select(Name))}{(needers.Count > 3 ? ", …" : "")}";
            var strippable = missing.NeededBy.Count(r => BulkStrip.TopLevelName(r, missing.Reference) is not null);
            if (missing.AvailableElsewhere is { Location: PackageLocation.Archive } copy)
            {
                return new HealthProblem(HealthProblemTypes.MissingDependency, missing.Reference, missing.Reference, detail)
                {
                    Packages = needers,
                    FixKind = HealthFixKinds.Restore,
                    FixTargets = [copy],
                    Subject = missing,
                    FixNote = $"The archive has {Name(copy)}: restoring copies it into AddonPackages.",
                };
            }
            var where = missing.AvailableElsewhere?.Location switch
            {
                PackageLocation.Inbox => "It is in the inbox: import it from there.",
                PackageLocation.Keep => "It is in the Keep folder: move it back from there.",
                _ => "",
            };
            return new HealthProblem(HealthProblemTypes.MissingDependency, missing.Reference, missing.Reference, detail)
            {
                Packages = needers,
                FixKind = where.Length == 0 && strippable > 0 ? HealthFixKinds.StripDependency : null,
                Subject = missing,
                FixNote = where.Length > 0 ? where
                    : strippable > 0 ? $"Not in the archive. Strip it removes it from the meta.json of {Plural(strippable, "package", "packages")} that list it, so VaM stops reporting it."
                    : "Not in the archive, and only nested under other dependencies: strip it from those packages' detail pane, or find it on the Hub.",
            };
        }).ToList();

    private static List<HealthProblem> Unreadable(PackageIndex index) =>
        index.Records
            .Where(r => r.Unreadable && r.Location is PackageLocation.AddonPackages or PackageLocation.Archive or PackageLocation.Keep)
            .OrderBy(r => r.Location)
            .ThenBy(Name, StringComparer.OrdinalIgnoreCase)
            // The location is part of the key: ignoring a broken file in the archive doesn't hide a broken copy installed later.
            .Select(r => new HealthProblem(HealthProblemTypes.Unreadable, $"{LocationName(r.Location)}/{Name(r)}", Name(r),
                $"{LocationName(r.Location)} · {(string.IsNullOrWhiteSpace(r.Reason) ? "It couldn't be read." : r.Reason)}")
            {
                Size = r.Size,
                Packages = [r],
                // Installed: VaM tries to load it at every start. Delete moves it out to the To be deleted folder, which only you empty.
                FixKind = r.Location == PackageLocation.AddonPackages ? HealthFixKinds.MoveToBeDeleted : null,
                FixTargets = r.Location == PackageLocation.AddonPackages ? [r] : [],
                FixNote = r.Location == PackageLocation.AddonPackages
                    ? "Moves it to your To be deleted folder; nothing is deleted. Download it again if you still want it."
                    : "Not loaded by VaM. The archive never changes; download it again if you need it.",
            })
            .ToList();

    private static List<HealthProblem> Duplicates(IReadOnlyList<DuplicateGroup> duplicates) =>
        duplicates.Select(group => new HealthProblem(HealthProblemTypes.Duplicate, group.FullName, group.FullName,
            group.NeedsChoice
                ? $"{Plural(group.Copies.Count, "copy", "copies")} at the same folder depth: pick the one to keep on Cleanup › Duplicates."
                : $"{Plural(group.Copies.Count, "copy", "copies")} · keeps {group.Keep!.Path}")
        {
            Size = group.NeedsChoice ? group.Copies.Skip(1).Sum(c => c.Size) : group.ExtraSize,
            Packages = group.Copies,
            FixKind = group.NeedsChoice ? null : HealthFixKinds.RemoveDuplicates,
            Subject = group,
            FixNote = group.NeedsChoice
                ? "Which copy to keep is yours to pick, on Cleanup › Duplicates."
                : "The extra copies are deleted against an identical archive copy, or moved to the To be deleted folder.",
        }).ToList();

    private static List<HealthProblem> OldVersions(CleanupAnalyzer cleanup) =>
        cleanup.OldVersions().Select(item => new HealthProblem(HealthProblemTypes.OldVersion, Name(item.Record), Name(item.Record), item.Reason)
        {
            Size = item.Size,
            Packages = [item.Record],
            FixKind = HealthFixKinds.Disable,
            FixTargets = [item.Record],
            FixNote = "Archives it (an archive copy first) and takes it out of AddonPackages, as Cleanup does.",
        }).ToList();

    private static List<HealthProblem> Security(PackageIndex index) =>
        index.In(PackageLocation.AddonPackages)
            .Where(r => r.Security?.IsFlagged == true)
            .OrderBy(r => r.Security!.Verdict == SecurityVerdict.PossibleMalware ? 0 : 1)
            .ThenBy(Name, StringComparer.OrdinalIgnoreCase)
            .Select(r =>
            {
                var report = r.Security!;
                var top = report.Flags.OrderByDescending(f => f.Level).FirstOrDefault();
                var detail = $"{SecurityReport.Label(report.Verdict)} · {Plural(report.Flags.Count, "flag", "flags")}{(top is null ? "" : $" · {top.File}: {top.Reason}")}";
                return new HealthProblem(HealthProblemTypes.Security, Name(r), Name(r), detail)
                {
                    Packages = [r],
                    FixKind = r.Unreadable ? null : HealthFixKinds.StripCode,
                    FixTargets = r.Unreadable ? [] : [r],
                    FixNote = "Removes the flagged files from the package, its original archived first; scenes that use the plugin may stop working.",
                };
            })
            .ToList();

    private static List<HealthProblem> Bloat(PackageIndex index, HealthInputs inputs)
    {
        if (inputs.BundledOriginals is null)
            return [];
        return index.In(PackageLocation.AddonPackages)
            .Where(r => !r.Unreadable && inputs.IsLook(r) && inputs.BundleAccepted?.Invoke(r) != true)
            .Select(r => (Record: r, Count: inputs.BundledOriginals(r)))
            .Where(x => x.Count > 0)
            .OrderByDescending(x => x.Count)
            .ThenBy(x => Name(x.Record), StringComparer.OrdinalIgnoreCase)
            .Select(x => new HealthProblem(HealthProblemTypes.Bloat, Name(x.Record), Name(x.Record),
                $"Bundles {Plural(x.Count, "item", "items")} whose original package is installed")
            {
                Packages = [x.Record],
                FixKind = HealthFixKinds.Debloat,
                FixTargets = [x.Record],
                FixNote = "Removes the bundled copies and points the look at the installed originals; the original look is archived first.",
            })
            .ToList();
    }

    private static List<HealthProblem> DuplicateMorphs(DuplicateMorphReport report) =>
        report.SameName.Select(group =>
        {
            var candidates = report.DebloatCandidates([group]);
            var original = group.Copies.FirstOrDefault(c => c.IsOriginal)?.Package;
            var content = group.AllIdentical ? "byte-identical" : $"{group.Variants:N0} different contents";
            var figure = group.Figure.Length == 0 ? "" : group.Figure.Replace('_', ' ') + " · ";
            var detail = $"{figure}{group.ShapeSize:N0} bytes · {Plural(group.Copies.Count, "copy", "copies")} in {Plural(group.Packages, "package", "packages")} · {content}{(original is null ? "" : $" · original pack {Name(original)}")}";
            return new HealthProblem(HealthProblemTypes.DuplicateMorph, group.Key, group.DisplayName, detail)
            {
                OlderKey = KeyOf(HealthProblemTypes.DuplicateMorph, group.NameKey),
                Packages = group.Copies.Select(c => c.Package).DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList(),
                FixKind = candidates.Count > 0 ? HealthFixKinds.Debloat : null,
                FixTargets = candidates,
                Subject = group,
                FixNote = candidates.Count > 0
                    ? $"Sends {Plural(candidates.Count, "package", "packages")} holding an identical copy to de-bloat; the original pack is kept."
                    : "No identical copy can be sent to de-bloat (different contents, or the copies are originals or used by other packages).",
            };
        }).ToList();

    private static List<HealthProblem> Preload(DuplicateMorphReport report) =>
        report.Packages
            .Where(p => p.Preload)
            .OrderByDescending(p => p.StartupMorphs)
            .ThenBy(p => Name(p.Package), StringComparer.OrdinalIgnoreCase)
            .Select(p => new HealthProblem(HealthProblemTypes.PreloadMorphs, Name(p.Package), Name(p.Package),
                $"Loads {Plural(p.StartupMorphs, "morph", "morphs")} at every startup{(p.DuplicateNames > 0 ? $" · {p.DuplicateNames:N0} also in other packages" : "")}")
            {
                Packages = [p.Package],
                FixNote = "No fix yet: turning preload morphs off comes with D18-3.",
            })
            .ToList();

    private static List<HealthProblem> Notes(PackageIndex index, Func<IndexRecord, string?>? note)
    {
        if (note is null)
            return [];
        // One line per package (a note follows the package across versions): the newest version's note.
        return index.Records
            .Where(r => r.PackageId is not null && r.Location != PackageLocation.Inbox)
            .GroupBy(r => r.PackageId!, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(r => r.Location == PackageLocation.AddonPackages).ThenByDescending(r => r.Version ?? 0).First())
            .Select(r => (Record: r, Text: note(r)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .OrderBy(x => x.Record.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(x => new HealthProblem(HealthProblemTypes.Note, x.Record.PackageId!, Name(x.Record), FirstLine(x.Text!))
            {
                Packages = [x.Record],
            })
            .ToList();
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n')[0].Trim();
        return line.Length > 160 ? line[..157] + "…" : line;
    }

    private static string LocationName(PackageLocation location) => location switch
    {
        PackageLocation.AddonPackages => "AddonPackages",
        PackageLocation.Archive => "Archive",
        PackageLocation.Keep => "Keep folder",
        _ => "Inbox",
    };
}
