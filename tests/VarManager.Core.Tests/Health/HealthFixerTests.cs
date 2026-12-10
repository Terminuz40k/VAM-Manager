using VarManager.Core.Cleanup;
using VarManager.Core.Health;
using VarManager.Core.Index;
using VarManager.Core.Security;

namespace VarManager.Core.Tests.Health;

/// <summary>D18-5: each Fix goes to the feature that owns it, with the packages as the index has them now.</summary>
public class HealthFixerTests
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Kind, IReadOnlyList<string> Paths)> _calls = [];

    private static IndexRecord Rec(string fullName, string folder = Addon, PackageLocation location = PackageLocation.AddonPackages,
        bool unreadable = false, SecurityReport? security = null, string[]? dependencies = null, long size = 100)
    {
        var parts = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(folder, fullName + ".var"), Location = location, FullName = fullName,
            Creator = parts[0], Package = parts[1], Version = int.Parse(parts[2]), Size = size, Unreadable = unreadable, Security = security,
            Dependencies = dependencies ?? [], AllDependencies = dependencies ?? [],
        };
    }

    private static readonly SecurityReport Flagged = new()
    {
        Verdict = SecurityVerdict.Suspicious,
        Flags = [new SecurityFlag("Custom/Scripts/P.cs", 3, "open-url", "opens a web address", SecurityVerdict.Suspicious)],
    };

    /// <summary>One problem of every kind with a fix.</summary>
    private static PackageIndex Library() => new(
    [
        Rec("Gale.Bob.1"), Rec("Gale.Bob.2"),
        Rec("Kestrel.Hana.1", dependencies: ["Velvet.Noor.2", "Moss.Gone.latest"]),
        Rec("Velvet.Noor.2", @"D:\Archive\Velvet", PackageLocation.Archive),
        Rec("Lark.Dup.1"), Rec("Lark.Dup.1", Path.Combine(Addon, "Sorted")),
        Rec("Broken.Zip.1", unreadable: true),
        Rec("Synth.Risky.1", security: Flagged),
    ]);

    private static HealthReport Gather(PackageIndex index) => HealthCheck.Gather(new HealthInputs
    {
        Index = index,
        IsLook = r => r.Package == "Hana",
        BundledOriginals = r => r.Package == "Hana" ? 2 : 0,
    }, DateTimeOffset.UnixEpoch);

    /// <summary>Fake features: each records its call and puts what it got in the queue, unless told to refuse.</summary>
    private HealthFixActions Actions(PackageIndex index, params string[] refuse)
    {
        Task<string> Stage(string kind, IEnumerable<string> paths)
        {
            var list = paths.ToList();
            _calls.Add((kind, list));
            if (refuse.Contains(kind))
                return Task.FromResult($"{kind} refused");
            foreach (var path in list)
                _queued.Add(path);
            return Task.FromResult($"{kind} staged");
        }
        return new HealthFixActions
        {
            Current = () => index,
            IsQueued = _queued.Contains,
            Restore = r => Stage("restore", r.Select(x => x.Path)),
            StripDependency = m => Stage("strip", m.NeededBy.Select(x => x.Path)),
            MoveToBeDeleted = r => Stage("delete", r.Select(x => x.Path)),
            RemoveDuplicates = g => Stage("duplicates", g.SelectMany(x => x.Extras).Select(x => x.Path)),
            Disable = r => Stage("disable", r.Select(x => x.Path)),
            StripCode = r => Stage("code", r.Select(x => x.Path)),
            Debloat = r => Stage("debloat", r.Select(x => x.Path)),
        };
    }

    private static List<HealthProblem> Fixable(HealthReport report) => report.Groups.SelectMany(g => g.Shown).Where(p => p.CanFix).ToList();

    [Fact]
    public async Task Every_fix_kind_goes_to_its_own_feature_and_is_staged()
    {
        var index = Library();
        var problems = Fixable(Gather(index));

        var result = await HealthFixer.StageAsync(problems, Actions(index));

        var byKind = _calls.ToDictionary(c => c.Kind, c => c.Paths.Select(Path.GetFileName).ToList());
        Assert.Equal(["Velvet.Noor.2.var"], byKind["restore"]);
        Assert.Equal(["Kestrel.Hana.1.var"], byKind["strip"]);
        Assert.Equal(["Broken.Zip.1.var"], byKind["delete"]);
        Assert.Equal(@"C:\VaM\AddonPackages\Lark.Dup.1.var", Assert.Single(_calls.Single(c => c.Kind == "duplicates").Paths));
        Assert.Equal(["Gale.Bob.1.var"], byKind["disable"]);
        Assert.Equal(["Synth.Risky.1.var"], byKind["code"]);
        Assert.Equal(["Kestrel.Hana.1.var"], byKind["debloat"]);
        Assert.Equal(problems.Select(p => p.Key).Order(), result.StagedKeys.Order());
        Assert.Contains("disable staged", result.Notice);
    }

    [Fact]
    public async Task A_fix_the_feature_refused_is_not_reported_as_staged()
    {
        var index = Library();
        var problems = Fixable(Gather(index)).Where(p => p.Type == HealthProblemTypes.OldVersion).ToList();

        var result = await HealthFixer.StageAsync(problems, Actions(index, "disable"));

        Assert.Empty(result.StagedKeys);
        Assert.Equal("disable refused", result.Notice);
    }

    [Fact]
    public async Task Two_missing_dependencies_of_one_package_count_as_staged_once_the_package_is_queued()
    {
        var index = new PackageIndex([Rec("Kestrel.Hana.1", dependencies: ["Moss.Gone.latest", "Moss.Lost.3"])]);
        var problems = Fixable(Gather(index)).Where(p => p.Type == HealthProblemTypes.MissingDependency).ToList();
        Assert.Equal(2, problems.Count);
        var actions = Actions(index);
        // The second strip is refused as already queued (as StripPlanner does); the package is in the queue for strip either way.
        var first = true;
        actions = new HealthFixActions
        {
            Current = actions.Current,
            IsQueued = actions.IsQueued,
            StripDependency = m =>
            {
                if (first)
                    _queued.Add(m.NeededBy[0].Path);
                first = false;
                return Task.FromResult("strip");
            },
        };

        var result = await HealthFixer.StageAsync(problems, actions);

        Assert.Equal(2, result.StagedKeys.Count);
    }

    [Fact]
    public async Task A_line_whose_packages_changed_since_the_check_stages_nothing()
    {
        var before = Library();
        var problems = Fixable(Gather(before));
        // The kept copy of the duplicate was removed, Gale.Bob.1 was replaced by a different file, and the
        // missing dependency was installed since the check.
        var after = new PackageIndex(before.Records
            .Where(r => !r.Path.Contains("Sorted"))
            .Select(r => r.FullName == "Gale.Bob.1" ? r with { Size = 999 } : r)
            .Append(Rec("Moss.Gone.1")));

        var result = await HealthFixer.StageAsync(problems.Where(p => p.Type is HealthProblemTypes.Duplicate or HealthProblemTypes.OldVersion
            || p.Title == "Moss.Gone.latest").ToList(), Actions(after));

        Assert.Empty(_calls);
        Assert.Empty(result.StagedKeys);
        Assert.Equal($"3 lines {HealthFixer.ChangedNotice}", result.Notice);
    }

    [Fact]
    public async Task Fixes_get_the_records_as_the_index_has_them_now()
    {
        var before = Library();
        var problem = Fixable(Gather(before)).Single(p => p.Type == HealthProblemTypes.Security);
        var now = before.Records.Select(r => r.FullName == "Synth.Risky.1" ? r with { Sha256 = "abc" } : r).ToList();
        IReadOnlyList<IndexRecord>? got = null;

        await HealthFixer.StageAsync([problem], new HealthFixActions
        {
            Current = () => new PackageIndex(now),
            IsQueued = _ => true,
            StripCode = records =>
            {
                got = records;
                return Task.FromResult("");
            },
        });

        Assert.Equal("abc", Assert.Single(got!).Sha256);
    }

    [Fact]
    public async Task A_fix_the_app_does_not_offer_is_not_staged()
    {
        var index = Library();
        var problems = Fixable(Gather(index)).Where(p => p.Type == HealthProblemTypes.Bloat).ToList();

        var result = await HealthFixer.StageAsync(problems, new HealthFixActions { Current = () => index, IsQueued = _ => true });

        Assert.Empty(result.StagedKeys);
    }
}
