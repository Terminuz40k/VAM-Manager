using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T7-8: the Cleanup tab's Genitals part: there when the look has a genitals map, with the reason when it
/// isn't; what to add when the layout files are missing; the job it builds (the template, the maps and the
/// look's torso next to them, no DAZ figure); regions, mirror, spots and paintings kept per look.
/// The clean job is the stand-in of <see cref="CleanupReviewTests"/>.
/// </summary>
public class CleanupGenitalsTests : IDisposable
{
    private static readonly TimeSpan Limit = TextureStudioRunTests.Limit;

    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    private (StudioFixture Fixture, CleanupReviewTests.FakeClean Job, CleanupTabViewModel Tab) Arrange(bool layout = true, bool lookGenitals = true, string tile = "genitals")
    {
        var fake = new CleanupReviewTests.FakeClean();
        var fixture = new StudioFixture(registry: new JobRegistry().Register(fake), genitals: layout, lookGenitals: lookGenitals);
        _fixtures.Add(fixture);
        return (fixture, fake, (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", tile));
    }

    private static StudioChoice Choice(CleanupTabViewModel tab) => tab.Tiles.Single(t => t.Id == TextureSlots.Genitals);

    private static JobFile Job(CleanupTabViewModel tab)
    {
        Assert.True(tab.CanBuild, tab.ProblemsText);
        return JobFile.Parse(tab.JobJson);
    }

    private static string Template(StudioFixture f) => GenitalTemplate.Find([f.Paths.DazFilesFolder])!;

    [Fact]
    public void A_look_with_a_genitals_map_has_the_part_and_its_job_reads_the_template_and_the_torso_next_to_it()
    {
        var (fixture, _, tab) = Arrange();
        Assert.Equal(["face", "torso", "limbs", "genitals"], tab.Tiles.Select(t => t.Id));
        Assert.True(Choice(tab).IsEnabled);
        Assert.False(tab.HasGenitalsNote);

        var job = Job(tab);
        Assert.Equal("genitals", job.Parameters["tile"]!.GetValue<string>());
        Assert.Equal("diffuse," + CleanJob.TorsoRole, job.Parameters["roles"]!.GetValue<string>());
        Assert.Equal(FemaleBaseMaps.Folder(fixture.Vam), job.Parameters["femaleBase"]!.GetValue<string>());
        Assert.Equal(3, job.Inputs.Count);
        Assert.Equal(Template(fixture), job.Inputs[0]);
        Assert.EndsWith("genitalsD.png", job.Inputs[1]);
        Assert.EndsWith("torsoD.png", job.Inputs[2]);
        Assert.Contains(tab.Sources, s => s.Role == "Torso next to it (read only)");
        Assert.DoesNotContain(tab.Sources, s => s.Role.EndsWith("(.dsf)", StringComparison.Ordinal));
        // The preview compares the genitals map, not the torso the job only reads.
        Assert.Equal(["genitals"], tab.Preview.Tiles.Select(t => t.Id));
        // The genitals-tile step (T11-8) is the torso's.
        Assert.Contains("pick the torso", tab.Genitals!.Problem);
    }

    [Fact]
    public void The_torso_job_is_as_before()
    {
        var (_, _, tab) = Arrange(tile: "torso");
        var job = Job(tab);
        Assert.Equal("diffuse", job.Parameters["roles"]!.GetValue<string>());
        Assert.False(job.Parameters.ContainsKey("femaleBase"));
        Assert.EndsWith(".dsf", job.Inputs[0]);
        Assert.Equal(3, job.Inputs.Count);
    }

    [Fact]
    public void A_look_without_a_genitals_map_says_why_the_part_cant_be_picked()
    {
        var (_, _, tab) = Arrange(lookGenitals: false, tile: "torso");
        Assert.False(Choice(tab).IsEnabled);
        Assert.Contains("no genitals map", tab.GenitalsNote);
        Assert.Equal(tab.GenitalsNote, Choice(tab).ToolTip);
        Assert.Equal("torso", Job(tab).Parameters["tile"]!.GetValue<string>());

        // Picked anyway (another look had it a moment ago): back to the torso, with its regions.
        tab.SelectTile("genitals");
        Assert.Equal("torso", tab.Tile);
        Assert.DoesNotContain("anus", tab.RegionChoices);
        Assert.Equal("torso", Job(tab).Parameters["tile"]!.GetValue<string>());
    }

    [Fact]
    public void Missing_layout_files_are_named_with_where_they_go()
    {
        // No VaM folder at all.
        var (_, _, none) = Arrange(layout: false);
        Assert.True(Choice(none).IsEnabled);
        Assert.False(none.CanBuild);
        Assert.Contains("VaM folder in Settings", none.ProblemsText);
        Assert.Contains(GenitalTemplate.FileName, none.ProblemsText);

        var (fixture, _, tab) = Arrange();
        File.Delete(Template(fixture));
        tab.Refresh();
        Assert.False(tab.CanBuild);
        Assert.Contains(GenitalTemplate.FileName, tab.ProblemsText);
        Assert.Contains(fixture.Paths.DazFilesFolder!, tab.ProblemsText);
        Assert.DoesNotContain("Settings", tab.ProblemsText);
        Assert.Contains(GenitalTemplate.FileName, tab.GenitalsNote);
        Assert.Contains(tab.Sources, s => s.Role == "Genitals UV template" && s.IsMissing);

        // The map is still shown, and the other parts still work.
        Assert.True(tab.HasTileImage);
        tab.SelectTile("limbs");
        Job(tab);
        Assert.False(tab.HasGenitalsNote);

        File.Delete(Path.Combine(FemaleBaseMaps.Folder(fixture.Vam), FemaleBaseMaps.GenitalsDiffuse));
        tab.SelectTile("genitals");
        Assert.Contains(FemaleBaseMaps.GenitalsDiffuse, tab.ProblemsText);
    }

    [Fact]
    public async Task Spots_are_found_unticked_painted_and_kept_like_on_the_torso()
    {
        var (fixture, fake, tab) = Arrange();
        await tab.RunAsync().WaitAsync(Limit);
        Assert.True(fake.Jobs[^1].Parameters["detectOnly"]!.GetValue<bool>());
        Assert.True(tab.IsReviewing, tab.ProblemsText);
        Assert.Equal(4, tab.Candidates.Count);

        tab.ToggleAt(120, 130);
        tab.SelectTool("fix");
        tab.BrushSize = 12;
        tab.Paint((60, 60), (70, 60));
        // Mirror: the tile is symmetric about its middle column.
        tab.MirrorCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.Null(tab.MaskNotice);
        var fix = tab.Layer(MaskRoles.Fix).Mask!;
        Assert.Equal(255, fix.Values[60 * 256 + 60]);
        Assert.Equal(255, fix.Values[60 * 256 + 195]);

        var job = Job(tab);
        Assert.Equal($"diffuse,{CleanJob.TorsoRole},fix", job.Parameters["roles"]!.GetValue<string>());
        Assert.Equal("genitals-d0002", job.Parameters["disable"]!.GetValue<string>());
        Assert.StartsWith(fixture.Paths.CleanupMasksFolder, job.Inputs[3]);

        // A new session: the choices file and the painting are there again, and the torso has its own.
        var store = new CleanupChoicesStore(fixture.Paths.ChoicesFile);
        store.Load();
        var look = fixture.Studio.Look!.Key;
        Assert.Equal(["genitals-d0002"], store.Disabled(look, "genitals"));
        Assert.Single(store.Masks(look, "genitals"));
        Assert.Empty(store.Disabled(look, "torso"));
        tab.SelectTile("torso");
        Assert.False(tab.Layer(MaskRoles.Fix).HasPaint);
        tab.SelectTile("genitals");
        Assert.True(tab.Layer(MaskRoles.Fix).HasPaint);
    }

    [Fact]
    public async Task A_region_of_the_genitals_map_goes_into_the_job_as_a_mask()
    {
        var (fixture, _, tab) = Arrange();
        Assert.Equal([CleanupMaskLayer.NoRegion, .. GenitalCleanLayout.RegionNames], tab.RegionChoices);
        await tab.RunAsync().WaitAsync(Limit);
        tab.SelectTool("protect");
        tab.Layer(MaskRoles.Protect).Region = GenitalCleanLayout.Vulva;
        await tab.Pending.WaitAsync(Limit);

        var job = Job(tab);
        Assert.EndsWith(",protect", job.Parameters["roles"]!.GetValue<string>());
        var mask = ImageIO.Load(job.Inputs[^1]).Image[0];
        var layout = new GenitalCleanLayout(new GenitalMaskCache(fixture.Paths.CacheFolder).GetOrBuild(GenitalMaskSources.FromFiles(Template(fixture),
            Path.Combine(FemaleBaseMaps.Folder(fixture.Vam), FemaleBaseMaps.TorsoDiffuse), Path.Combine(FemaleBaseMaps.Folder(fixture.Vam), FemaleBaseMaps.GenitalsDiffuse)), 256));
        Assert.Equal(layout.Region(GenitalCleanLayout.Vulva).Select(v => v > 0.5f), mask.Select(v => v > 0.5f));
        Assert.Contains(mask, v => v > 0.5f);
        Assert.NotNull(tab.Layer(MaskRoles.Protect).RegionPreview);

        tab.SelectTile("torso");
        Assert.DoesNotContain(GenitalCleanLayout.Anus, tab.RegionChoices);
    }
}
