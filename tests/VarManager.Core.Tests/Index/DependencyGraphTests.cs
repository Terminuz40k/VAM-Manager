using VarManager.Core.Index;

namespace VarManager.Core.Tests.Index;

/// <summary>
/// The fixture graph (installed unless noted):
///
///   Look.A.1 ──► Hair.H.latest ──► Base.B.min2 ──► Core.C.1
///        │                                  (Base.B.2 and .3 installed: min2 → 3)
///        └──► Morph.M.5   (only Morph.M.4 installed → missing)
///   Cyc.X.1 ──► Cyc.Y.1 ──► Cyc.X.1   (a cycle)
///   Gone.G.1 needed by Look.A.1 transitively (declared nested in Look.A's meta) → missing
///   Old.O.1 is only in the archive; Look.Z.1 needs it → missing, available elsewhere
///   Broken.U.1 installed but unreadable: not a valid target
/// </summary>
public class DependencyGraphTests
{
    private const string Addon = @"C:\VaM\AddonPackages\";
    private const string Archive = @"D:\Archive\";

    private readonly PackageIndex _index = new(
    [
        Rec(Addon, "Look", "A", 1, deps: ["Hair.H.latest", "Morph.M.5"], all: ["Hair.H.latest", "Morph.M.5", "Base.B.min2", "Gone.G.1"]),
        Rec(Addon, "Hair", "H", 1, deps: ["Base.B.min2"]),
        Rec(Addon, "Hair", "H", 2, deps: ["Base.B.min2"]),
        Rec(Addon, "Base", "B", 2, deps: ["Core.C.1"]),
        Rec(Addon, "Base", "B", 3, deps: ["Core.C.1"]),
        Rec(Addon, "Core", "C", 1),
        Rec(Addon, "Morph", "M", 4),
        Rec(Addon, "Cyc", "X", 1, deps: ["Cyc.Y.1"]),
        Rec(Addon, "Cyc", "Y", 1, deps: ["Cyc.X.1"]),
        Rec(Addon, "Look", "Z", 1, deps: ["Old.O.1", "Broken.U.1"]),
        Rec(Archive, "Old", "O", 1),
        Rec(Addon, "Broken", "U", 1) with { Unreadable = true, Reason = "The zip is damaged" },
    ]);

    private DependencyGraph Graph => new(_index);

    private IndexRecord Get(string fullName) =>
        _index.ByFullName(fullName).Single(r => r.Location == PackageLocation.AddonPackages || fullName == "Old.O.1");

    [Fact]
    public void References_resolve_like_VaM_against_installed_packages()
    {
        var g = Graph;

        Assert.Equal("Hair.H.2", g.Resolve("Hair.H.latest")!.FullName);
        Assert.Equal("Base.B.3", g.Resolve("base.b.MIN2")!.FullName);
        Assert.Equal("Core.C.1", g.Resolve("Core.C.1")!.FullName);
        Assert.Null(g.Resolve("Morph.M.5"));
        Assert.Null(g.Resolve("Base.B.min4"));
        Assert.Null(g.Resolve("not a reference"));
    }

    [Fact]
    public void Archive_and_unreadable_packages_are_not_installed()
    {
        var g = Graph;

        Assert.Null(g.Resolve("Old.O.1"));
        Assert.Null(g.Resolve("Broken.U.1"));
        Assert.Equal(@"D:\Archive\Old.O.1.var", g.ResolveElsewhere("Old.O.1")!.Path);
        Assert.DoesNotContain(g.Installed, r => r.FullName is "Old.O.1" or "Broken.U.1");
    }

    [Fact]
    public void Direct_dependencies_show_what_each_reference_resolves_to()
    {
        var deps = Graph.DirectDependencies(Get("Look.A.1"));

        Assert.Equal(["Hair.H.latest", "Morph.M.5"], deps.Select(d => d.Reference));
        Assert.Equal("Hair.H.2", deps[0].Target!.FullName);
        Assert.True(deps[1].IsMissing);
    }

    [Fact]
    public void Missing_dependencies_include_nested_references_from_meta_json()
    {
        Assert.Equal(["Morph.M.5", "Gone.G.1"], Graph.MissingDependencies(Get("Look.A.1")));
        Assert.Empty(Graph.MissingDependencies(Get("Hair.H.2")));
    }

    [Fact]
    public void Transitive_dependencies_follow_a_chain_through_installed_packages()
    {
        var deps = Graph.TransitiveDependencies(Get("Look.A.1")).Select(r => r.FullName);

        Assert.Equal(["Hair.H.2", "Base.B.3", "Core.C.1"], deps);
    }

    [Fact]
    public void Cycles_are_followed_once_and_do_not_include_the_start()
    {
        var g = Graph;

        Assert.Equal(["Cyc.Y.1"], g.TransitiveDependencies(Get("Cyc.X.1")).Select(r => r.FullName));
        Assert.Equal(["Cyc.X.1"], g.TransitiveDependencies(Get("Cyc.Y.1")).Select(r => r.FullName));
        Assert.Equal(["Cyc.Y.1"], g.UsedByTransitively(Get("Cyc.X.1")).Select(r => r.FullName));
    }

    [Fact]
    public void Used_by_lists_direct_and_transitive_dependents()
    {
        var g = Graph;
        var core = Get("Core.C.1");

        Assert.Equal(["Base.B.2", "Base.B.3"], g.UsedBy(core).Select(r => r.FullName).Order());
        Assert.Equal(["Base.B.2", "Base.B.3", "Hair.H.1", "Hair.H.2", "Look.A.1"],
            g.UsedByTransitively(core).Select(r => r.FullName).Order());
        Assert.Empty(g.UsedBy(Get("Look.A.1")));
    }

    [Fact]
    public void Only_the_version_a_reference_resolves_to_is_used()
    {
        var g = Graph;

        Assert.DoesNotContain(g.UsedBy(Get("Base.B.2")), r => r.FullName!.StartsWith("Hair"));
        Assert.Equal(["Hair.H.1", "Hair.H.2"], g.UsedBy(Get("Base.B.3")).Select(r => r.FullName).Order());
        Assert.Empty(g.UsedBy(Get("Hair.H.1")));
        Assert.Equal(["Look.A.1"], g.UsedBy(Get("Hair.H.2")).Select(r => r.FullName));
    }

    [Fact]
    public void Missing_report_names_a_dependency_by_its_most_common_spelling_whatever_the_order()
    {
        IndexRecord[] looks =
        [
            Rec(Addon, "Look", "Q", 1, deps: ["gone.skin.1"]),
            Rec(Addon, "Look", "R", 1, deps: ["Gone.Skin.1"]),
            Rec(Addon, "Look", "S", 1, deps: ["Gone.Skin.1"]),
        ];

        foreach (var order in new[] { looks, looks.Reverse().ToArray() })
        {
            var missing = Assert.Single(new DependencyGraph(new PackageIndex(order)).MissingReport());
            Assert.Equal("Gone.Skin.1", missing.Reference);
            Assert.Equal(3, missing.NeededBy.Count);
        }
    }

    [Fact]
    public void Missing_report_is_sorted_by_need_and_points_at_archive_copies()
    {
        var index = new PackageIndex(_index.Records.Append(
            Rec(Addon, "Look", "Q", 1, deps: ["Morph.M.5"])));

        var report = new DependencyGraph(index).MissingReport();

        Assert.Equal("Morph.M.5", report[0].Reference);
        Assert.Equal(["Look.A.1", "Look.Q.1"], report[0].NeededBy.Select(r => r.FullName).Order());
        Assert.Null(report[0].AvailableElsewhere);
        var old = report.Single(m => m.Reference == "Old.O.1");
        Assert.Equal(PackageLocation.Archive, old.AvailableElsewhere!.Location);
        // The broken file is in AddonPackages: it is missing, and it is not a copy to restore from.
        Assert.Null(report.Single(m => m.Reference == "Broken.U.1").AvailableElsewhere);
        Assert.Contains(report, m => m.Reference == "Gone.G.1");
    }

    [Fact]
    public void Missing_report_merges_spellings_of_the_same_reference()
    {
        var index = new PackageIndex(
        [
            Rec(Addon, "A", "One", 1, deps: ["Need.Pkg.LATEST"]),
            Rec(Addon, "A", "Two", 1, deps: ["need.pkg.latest"]),
        ]);

        var report = new DependencyGraph(index).MissingReport();

        var only = Assert.Single(report);
        Assert.Equal("Need.Pkg.latest", only.Reference);
        Assert.Equal(2, only.NeededBy.Count);
    }

    private static IndexRecord Rec(string folder, string creator, string package, int version, string[]? deps = null, string[]? all = null) => new()
    {
        Path = $"{folder}{creator}.{package}.{version}.var",
        Location = folder == Addon ? PackageLocation.AddonPackages : PackageLocation.Archive,
        FullName = $"{creator}.{package}.{version}",
        Creator = creator,
        Package = package,
        Version = version,
        Dependencies = deps ?? [],
        AllDependencies = all ?? deps ?? [],
    };
}
