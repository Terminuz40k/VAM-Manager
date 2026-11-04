using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Shared;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Index;

/// <summary>D6-1: the look heuristic on fixture packages, and overrides that survive a rescan.</summary>
public class LookDetectionTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _data;
    private readonly List<string> _reads = [];
    private readonly LibraryScanner _scanner;

    public LookDetectionTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _data = _temp.Combine("VarManagerData");
        _scanner = new LibraryScanner(path =>
        {
            lock (_reads)
                _reads.Add(Path.GetFileName(path));
            return VarReader.Read(path);
        });
    }

    public void Dispose() => _temp.Dispose();

    private ScanLocations Locations => new(_addon, null, null);

    private void BuildLibrary()
    {
        new VarBuilder("Kestrel", "Hana", 1).AddAppearancePreset("Hana").AddStagedScene("Set", 2, 30).Build(_addon);
        new VarBuilder("Velvet", "Noor", 1).AddStagedScene("Noor", 1, 4).AddHair("Bob").AddMorph("Nose").Build(_addon);
        new VarBuilder("Velvet", "Twins", 2).AddStagedScene("Twins", 2, 0).Build(_addon);
        new VarBuilder("Gale", "Bob", 3).AddHair("Bob").Build(_addon);
        new VarBuilder("Gale", "Room", 1).AddStagedScene("Room", 2, 12).Build(_addon);
        new VarBuilder("Gale", "Garden", 1).AddStagedScene("Garden", 0, 3).Build(_addon);
    }

    private static Dictionary<string, LookVerdict> Verdicts(PackageIndex index, UserStore? user = null) =>
        index.Records.ToDictionary(r => r.PackageId!, r => user is null ? LookDetection.For(r) : LookDetection.For(r, user));

    [Fact]
    public void Presets_and_people_only_scenes_are_looks_hair_rooms_and_gardens_are_not()
    {
        BuildLibrary();

        var verdicts = Verdicts(_scanner.FullScan(Locations).Index!);

        Assert.Equal(["Kestrel.Hana", "Velvet.Noor", "Velvet.Twins"], verdicts.Where(v => v.Value.IsLook).Select(v => v.Key).Order());
        Assert.Equal("Has a scene with 12 props", verdicts["Gale.Room"].Reason);
        Assert.Equal("Has a scene without a person", verdicts["Gale.Garden"].Reason);
        Assert.Equal("No appearance preset or scene", verdicts["Gale.Bob"].Reason);
    }

    [Fact]
    public void Staging_atoms_and_lights_are_not_props()
    {
        new VarBuilder("Velvet", "Noor", 1).AddStagedScene("Noor", 1, 4).Build(_addon);

        var scene = Assert.Single(_scanner.FullScan(Locations).Index!.Records.Single().Content!.Scenes);

        Assert.Equal(1, scene.Persons);
        Assert.Equal(4, scene.Props);
    }

    [Fact]
    public void Overrides_survive_a_full_rescan()
    {
        BuildLibrary();
        var user = new UserStore(_data);
        user.Load();
        user.SetLookOverride("gale.bob", LookOverride.Look);
        user.SetLookOverride("Velvet.Noor", LookOverride.NotLook);

        // A new start: user.json from disk, and an index rebuilt from scratch.
        var reloaded = new UserStore(_data);
        reloaded.Load();
        var verdicts = Verdicts(_scanner.FullScan(Locations).Index!, reloaded);

        Assert.True(verdicts["Gale.Bob"].IsLook);
        Assert.True(verdicts["Gale.Bob"].Overridden);
        Assert.False(verdicts["Velvet.Noor"].IsLook);
        Assert.Equal("Marked as not a look", verdicts["Velvet.Noor"].Reason);
        Assert.True(verdicts["Velvet.Twins"].IsLook);
    }

    [Fact]
    public void A_record_without_prop_counts_is_read_again_once_and_keeps_its_hash()
    {
        new VarBuilder("Velvet", "Noor", 1).AddStagedScene("Noor", 1, 4).Build(_addon);
        var first = _scanner.FullScan(Locations).Index!;
        var record = first.Records.Single();
        // As written by an older version: no props, but a cached hash.
        var old = record with
        {
            Sha256 = "abc123",
            Content = record.Content! with { Scenes = [.. record.Content.Scenes.Select(s => s with { Props = null })] },
        };
        Assert.True(old.NeedsReread);
        _reads.Clear();

        var second = _scanner.Refresh(new PackageIndex([old]), Locations).Index!;
        var third = _scanner.Refresh(second, Locations).Index!;

        Assert.Equal(["Velvet.Noor.1.var"], _reads);
        Assert.Equal(4, second.Records.Single().Content!.Scenes.Single().Props);
        Assert.Equal("abc123", third.Records.Single().Sha256);
    }

    [Fact]
    public void Clearing_an_override_hands_the_package_back_to_the_heuristic()
    {
        var user = new UserStore(_data);
        user.Load();
        user.SetLookOverride("Gale.Bob", LookOverride.Look);
        user.SetLookOverride("Gale.Bob", LookOverride.None);

        var reloaded = new UserStore(_data);
        reloaded.Load();

        Assert.Equal(LookOverride.None, reloaded.LookOverride("Gale.Bob"));
        Assert.Empty(reloaded.LoadResult!.Value.Packages);
    }

    [Fact]
    public void An_unreadable_user_file_is_kept_aside_not_discarded()
    {
        Directory.CreateDirectory(_data);
        File.WriteAllText(Path.Combine(_data, UserStore.FileName), "{ not json");
        var user = new UserStore(_data);

        user.Load();
        user.SetLookOverride("Gale.Bob", LookOverride.Look);

        Assert.NotNull(user.LoadResult!.PreservedFile);
        Assert.Equal("{ not json", File.ReadAllText(user.LoadResult.PreservedFile!));
    }
}
