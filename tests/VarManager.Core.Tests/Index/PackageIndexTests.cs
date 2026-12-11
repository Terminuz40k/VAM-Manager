using System.Diagnostics;
using VarManager.Core.Data;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Index;

[Collection(PerformanceCollection.Name)]
public class PackageIndexTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Record_is_built_from_a_read_package()
    {
        var builder = new VarBuilder("Velvetbox", "Ines_Portrait", 6)
            .DependsOn("Kestrel.HairPack_02.7", "Kestrel.Base.3")
            .AddHair("Bob", out var hair);
        builder.AddScene("Ines", persons: 2, hair);
        var path = builder.Build(_temp.Path);
        var info = new FileInfo(path);

        var record = IndexRecord.From(VarReader.Read(path), PackageLocation.AddonPackages, info.Length, info.LastWriteTimeUtc);

        Assert.Equal(path, record.Path);
        Assert.Equal("Velvetbox.Ines_Portrait.6", record.FullName);
        Assert.Equal("Velvetbox.Ines_Portrait", record.PackageId);
        Assert.Equal(6, record.Version);
        Assert.False(record.Unreadable);
        Assert.Equal(["Kestrel.HairPack_02.7"], record.Dependencies);
        Assert.Equal(["Kestrel.HairPack_02.7", "Kestrel.Base.3"], record.AllDependencies);
        Assert.Equal(2, record.Content!.PersonAtoms);
        Assert.Equal(1, record.Content.Hair);
        Assert.Null(record.Sha256);
    }

    [Fact]
    public void Unreadable_packages_get_a_record_with_the_reason()
    {
        var path = new VarBuilder("A", "B", 1).WithMetaStyle(MetaStyle.Broken).Build(_temp.Path);

        var record = IndexRecord.From(VarReader.Read(path), PackageLocation.Inbox, 10, DateTime.UtcNow);

        Assert.True(record.Unreadable);
        Assert.StartsWith("meta.json", record.Reason);
        Assert.Equal("A.B.1", record.FullName);
    }

    [Fact]
    public void Lookups_by_path_full_name_and_package_id_ignore_case()
    {
        var index = new PackageIndex(
        [
            Record(@"C:\VaM\AddonPackages\Kestrel.Hana.3.var", "Kestrel", "Hana", 3, PackageLocation.AddonPackages),
            Record(@"D:\Archive\Kestrel\Kestrel.Hana.3.var", "Kestrel", "Hana", 3, PackageLocation.Archive),
            Record(@"D:\Archive\Kestrel\Kestrel.Hana.2.var", "Kestrel", "Hana", 2, PackageLocation.Archive),
            Record(@"C:\VaM\AddonPackages\Velvetbox.Noor.2.var", "Velvetbox", "Noor", 2, PackageLocation.AddonPackages),
        ]);

        Assert.Equal(4, index.Count);
        Assert.NotNull(index.ByPath(@"c:\vam\addonpackages\KESTREL.HANA.3.VAR"));
        Assert.Equal(2, index.ByFullName("kestrel.hana.3").Count);
        Assert.Equal(3, index.ByPackageId("KESTREL.Hana").Count);
        Assert.Empty(index.ByPackageId("Kestrel.Hanami"));
        Assert.Equal(2, index.In(PackageLocation.AddonPackages).Count());
    }

    [Fact]
    public void Upsert_replaces_and_Remove_cleans_every_lookup()
    {
        var path = @"C:\VaM\AddonPackages\Kestrel.Hana.3.var";
        var index = new PackageIndex([Record(path, "Kestrel", "Hana", 3, PackageLocation.AddonPackages)]);

        index.Upsert(Record(path, "Kestrel", "Hana", 3, PackageLocation.AddonPackages) with { Size = 999 });

        Assert.Equal(1, index.Count);
        Assert.Single(index.ByFullName("Kestrel.Hana.3"));
        Assert.Equal(999, index.ByPath(path)!.Size);

        Assert.True(index.Remove(path));
        Assert.Equal(0, index.Count);
        Assert.Empty(index.ByFullName("Kestrel.Hana.3"));
        Assert.Empty(index.ByPackageId("Kestrel.Hana"));
        Assert.False(index.Remove(path));
    }

    [Fact]
    public void Save_and_load_round_trip()
    {
        var store = new IndexStore(_temp.Path);
        var when = new DateTimeOffset(2026, 11, 2, 16, 52, 0, TimeSpan.FromHours(1));
        var original = new PackageIndex(
        [
            Record(@"C:\VaM\AddonPackages\Kestrel.Hana.3.var", "Kestrel", "Hana", 3, PackageLocation.AddonPackages) with
            {
                Sha256 = "9f2c",
                Dependencies = ["A.B.latest"],
                AllDependencies = ["A.B.latest", "C.D.1"],
                Content = new IndexContent { Scenes = [new IndexScene("Saves/scene/x.json", 2), new IndexScene("Saves/scene/y.json", null)], Hair = 3, TotalSize = 1234 },
            },
            Record(@"C:\Inbox\Broken.Pkg.1.var", "Broken", "Pkg", 1, PackageLocation.Inbox) with { Unreadable = true, Reason = "The zip is damaged" },
        ], when);

        store.Save(original);
        var loaded = store.Load();

        Assert.Equal(DataFileLoadStatus.Loaded, loaded.Status);
        Assert.False(loaded.NeedsFullRescan);
        Assert.Equal(when, loaded.Index.ScannedAt);
        var hana = loaded.Index.ByFullName("Kestrel.Hana.3").Single();
        Assert.Equal(original.ByFullName("Kestrel.Hana.3").Single() with { Content = null, Dependencies = [], AllDependencies = [] },
            hana with { Content = null, Dependencies = [], AllDependencies = [] });
        Assert.Equal(["A.B.latest", "C.D.1"], hana.AllDependencies);
        Assert.Equal(2, hana.Content!.PersonAtoms);
        Assert.Null(hana.Content.Scenes[1].Persons);
        Assert.True(loaded.Index.ByFullName("Broken.Pkg.1").Single().Unreadable);
    }

    [Fact]
    public void Computed_properties_are_not_written()
    {
        var store = new IndexStore(_temp.Path);
        store.Save(new PackageIndex([Record(@"C:\x\A.B.1.var", "A", "B", 1, PackageLocation.AddonPackages) with { Content = new IndexContent() }]));

        var json = File.ReadAllText(store.FilePath);

        Assert.DoesNotContain("packageId", json);
        Assert.DoesNotContain("\"name\"", json);
        Assert.DoesNotContain("personAtoms", json);
    }

    [Fact]
    public void A_missing_index_asks_for_a_full_rescan()
    {
        var loaded = new IndexStore(_temp.Path).Load();

        Assert.True(loaded.NeedsFullRescan);
        Assert.Equal(0, loaded.Index.Count);
    }

    [Fact]
    public void A_corrupt_index_asks_for_a_full_rescan_instead_of_an_error()
    {
        var store = new IndexStore(_temp.Path);
        File.WriteAllText(store.FilePath, "{ \"records\": [ { \"path\": ");

        var loaded = store.Load();

        Assert.True(loaded.NeedsFullRescan);
        Assert.Equal(DataFileLoadStatus.Unreadable, loaded.Status);
        Assert.Equal(0, loaded.Index.Count);
    }

    [Fact]
    public void A_corrupt_index_with_a_good_backup_uses_the_backup()
    {
        var store = new IndexStore(_temp.Path);
        store.Save(new PackageIndex([Record(@"C:\x\A.B.1.var", "A", "B", 1, PackageLocation.AddonPackages)]));
        store.Save(new PackageIndex([Record(@"C:\x\A.B.2.var", "A", "B", 2, PackageLocation.AddonPackages)]));
        File.WriteAllText(store.FilePath, "garbage");

        var loaded = store.Load();

        Assert.False(loaded.NeedsFullRescan);
        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, loaded.Status);
        Assert.Single(loaded.Index.ByFullName("A.B.1"));
    }

    [Fact]
    public void A_10000_record_index_loads_in_under_2_seconds()
    {
        var store = new IndexStore(_temp.Path);
        var records = Enumerable.Range(0, 10_000).Select(i =>
            Record($@"C:\VaM\AddonPackages\Creator{i % 50}\Creator{i % 50}.Package{i}.{i % 5 + 1}.var", $"Creator{i % 50}", $"Package{i}", i % 5 + 1, PackageLocation.AddonPackages) with
            {
                Description = "A synthetic package with a reasonably long description, as real ones have.",
                Dependencies = [$"Creator{(i + 1) % 50}.Package{i + 1}.latest", $"Creator{(i + 2) % 50}.Package{i + 2}.min2"],
                AllDependencies = [$"Creator{(i + 1) % 50}.Package{i + 1}.latest", $"Creator{(i + 2) % 50}.Package{i + 2}.min2", $"Creator{(i + 3) % 50}.Package{i + 3}.1", $"Creator{(i + 4) % 50}.Package{i + 4}.2"],
                Content = new IndexContent { Scenes = [new IndexScene($"Saves/scene/Look{i}.json", 1), new IndexScene($"Saves/scene/Alt{i}.json", 2)], AppearancePresets = 1, Hair = 2, Morphs = 14, Textures = 6, TotalSize = 190_000_000 },
                Sha256 = i % 2 == 0 ? new string('a', 64) : null,
            });
        store.Save(new PackageIndex(records));

        var watch = Stopwatch.StartNew();
        var loaded = store.Load();
        watch.Stop();

        Assert.Equal(10_000, loaded.Index.Count);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}, file {new FileInfo(store.FilePath).Length:N0} bytes");
    }

    private static IndexRecord Record(string path, string creator, string package, int version, PackageLocation location) => new()
    {
        Path = path,
        Location = location,
        FullName = $"{creator}.{package}.{version}",
        Creator = creator,
        Package = package,
        Version = version,
        Size = 100,
        ModifiedUtc = new DateTime(2026, 3, 12, 10, 0, 0, DateTimeKind.Utc),
    };
}
