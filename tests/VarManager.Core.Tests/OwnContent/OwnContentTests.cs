using VarManager.Core.Archive;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.OwnContent;

/// <summary>D9-1: your own loose scenes and presets, and what they reference.</summary>
public class OwnContentTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _vam;

    public OwnContentTests()
    {
        _vam = Directory.CreateDirectory(_temp.Combine("VaM")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_vam, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string[] Roots => [Path.Combine(_vam, "Saves"), Path.Combine(_vam, "Custom")];

    [Fact]
    public void Scenes_presets_and_script_lists_in_Saves_and_Custom_are_read()
    {
        Write(@"Saves\scene\Evening.json", """{ "atoms" : [ { "url" : "Gale.Bob.3:/Custom/Hair/x.vam" } ] }""");
        Write(@"Custom\Atom\Person\Appearance\Me\Look.vap", """{ "storables" : [ { "url" : "Kestrel.Hana.latest:/Custom/x.jpg" } ] }""");
        Write(@"Custom\Scripts\Mine\Tools.cslist", "Moss.Tools.min2:/Custom/Scripts/a.cs\n");
        Write(@"Custom\Atom\Person\Textures\skin.jpg", "Gale.Bob.9:/not a text file we read");
        Write(@"Saves\scene\Empty.json", """{ "atoms" : [] }""");

        var index = OwnContentScanner.Refresh(new OwnContentIndex(), Roots);

        Assert.Equal(4, index.Files.Count);
        Assert.Equal(
            ["Gale.Bob.3", "Kestrel.Hana.latest", "Moss.Tools.min2"],
            index.WithReferences.SelectMany(f => f.References).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Generated_presets_are_found_by_their_package_folder()
    {
        Write(@"Custom\Atom\Person\Appearance\Velvet\Noor\Preset_Noor_Person.vap", "{}");
        Write(@"Custom\Atom\Person\Appearance\Me\Look.vap", "{}");
        Write(@"Custom\Atom\Person\BreastPhysics\Kestrel\Hana\Preset_Hana_Person.vap", "{}");
        var index = OwnContentScanner.Refresh(new OwnContentIndex(), Roots);

        var generated = new GeneratedPresets(index, _vam);

        static IndexRecord Rec(string creator, string package) => new() { Path = "x.var", Location = PackageLocation.AddonPackages, Creator = creator, Package = package };
        Assert.True(generated.For(Rec("velvet", "NOOR")));
        Assert.Equal("Preset_Noor_Person.vap", Path.GetFileName(Assert.Single(generated.Files(Rec("Velvet", "Noor")))));
        Assert.Empty(generated.Files(Rec("Kestrel", "Hana")));
        Assert.False(generated.For(Rec("Kestrel", "Hana")));
        Assert.False(generated.For(Rec("Me", "Look")));
        Assert.False(new GeneratedPresets(index, null).For(Rec("Velvet", "Noor")));
        Assert.True(generated.SameAs(new GeneratedPresets(index, _vam)));
        Assert.False(generated.SameAs(GeneratedPresets.None));
    }

    [Fact]
    public void A_refresh_only_reads_files_that_changed()
    {
        var scene = Write(@"Saves\scene\Evening.json", """{ "a" : "Gale.Bob.3:/x" }""");
        var first = OwnContentScanner.Refresh(new OwnContentIndex(), Roots);
        var unchanged = first.ByPath(scene)!;

        var second = OwnContentScanner.Refresh(first, Roots);
        Assert.Same(unchanged, second.ByPath(scene));

        File.WriteAllText(scene, """{ "a" : "Gale.Bob.4:/x" }""");
        File.SetLastWriteTimeUtc(scene, unchanged.ModifiedUtc.AddMinutes(1));
        var third = OwnContentScanner.Refresh(second, Roots);
        Assert.Equal(["Gale.Bob.4"], third.ByPath(scene)!.References);
    }

    [Fact]
    public void Hair_and_clothing_uses_are_kept_and_older_caches_are_read_again_once()
    {
        var scene = Write(@"Saves\scene\Evening.json",
            """{ "hair" : [ { "id" : "Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bob/Bob.vam" } ], "x" : "Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bob/Bob_D.jpg", "y" : "Custom/Clothing/Loose/Top.vam" }""");
        var first = OwnContentScanner.Refresh(new OwnContentIndex(), Roots);

        Assert.Equal(["Gale.Hairpack.2:/Custom/Hair/Female/Gale/Bob/Bob.vam"], first.ByPath(scene)!.WearableUses);
        Assert.Equal([scene], first.WearableUses.Select(u => u.File));

        // As cached by an older version: no item uses. The next refresh reads it again, once.
        var old = new OwnContentIndex([first.ByPath(scene)! with { WearableUses = null }]);
        var second = OwnContentScanner.Refresh(old, Roots);
        var third = OwnContentScanner.Refresh(second, Roots);

        Assert.NotNull(second.ByPath(scene)!.WearableUses);
        Assert.Same(second.ByPath(scene), third.ByPath(scene));
    }

    [Fact]
    public async Task The_service_keeps_its_cache_in_owncontent_json()
    {
        Write(@"Saves\scene\Evening.json", """{ "a" : "Gale.Bob.3:/x" }""");
        var data = _temp.Combine("VarManagerData");
        await new OwnContentService(data).RefreshAsync(_vam);

        var reloaded = new OwnContentService(data);

        Assert.Equal(["Gale.Bob.3"], Assert.Single(reloaded.Current.Files).References);
        Assert.True(File.Exists(Path.Combine(data, OwnContentService.FileName)));
    }

    [Fact]
    public void Disabling_a_package_your_own_scene_needs_warns_with_the_scene()
    {
        var scene = Write(@"Saves\scene\Evening.json", """{ "a" : "Gale.Bob.3:/x", "b" : "Moss.Tools.latest:/y" }""");
        var own = OwnContentScanner.Refresh(new OwnContentIndex(), Roots);
        var hair = new IndexRecord
        {
            Path = @"C:\VaM\AddonPackages\Gale.Bob.3.var", Location = PackageLocation.AddonPackages,
            FullName = "Gale.Bob.3", Creator = "Gale", Package = "Bob", Version = 3,
        };

        var impact = new DisableImpact(new PackageIndex([hair]), [hair], own);

        Assert.Equal([scene], impact.OwnDependents(hair).Select(f => f.Path));
        Assert.Equal([@"Needed by 1 of your own files: Saves\scene\Evening.json"], impact.Warnings(hair));
    }
}
