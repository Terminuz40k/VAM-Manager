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
    public void Without_a_look_or_with_only_a_genitals_normal_map_the_visible_note_says_what_is_missing()
    {
        var fixture = new StudioFixture(genitals: true, lookGenitals: false, pickFile: (_, _) => _pick);
        _fixtures.Add(fixture);
        var tab = fixture.Studio.Cleanup;
        tab.Refresh();
        Assert.False(Choice(tab).IsEnabled);
        Assert.Contains("pick a look", tab.GenitalsNote);

        TextureStudioJobTests.Arrange(fixture, "cleanup", "torso");
        _pick = Path.Combine(Directory.CreateDirectory(Path.Combine(fixture.Vam, "loose")).FullName, "n.png");
        File.WriteAllBytes(_pick, StudioFixture.Grey(StudioFixture.Size, 0.5f));
        fixture.Studio.LookMaps.Rows.Single(r => r.Zone == "genitals").Slots.Single(s => s.Map == "normal").PickCommand.Execute(null);
        Assert.False(Choice(tab).IsEnabled);
        Assert.Contains("diffuse is missing", tab.GenitalsNote);
        Assert.Contains("normal map", tab.GenitalsNote);
        Assert.DoesNotContain("no genitals map", tab.GenitalsNote);
    }

    private string? _pick;

    /// <summary>A loose map whose name says nothing: the run knows it was the face, whatever part is on screen when it is sent.</summary>
    [Fact]
    public async Task A_run_sent_from_the_history_keeps_its_part_after_another_part_is_picked()
    {
        var fixture = new StudioFixture(registry: new JobRegistry().Register(new SkinBuilderTrayTests.FakeMaps(CleanupTabViewModel.CleanJobType, "abc1_clean")),
            pickFile: (_, _) => _pick);
        _fixtures.Add(fixture);
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        _pick = Path.Combine(Directory.CreateDirectory(Path.Combine(fixture.Vam, "loose")).FullName, "abc1.png");
        File.WriteAllBytes(_pick, StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 11));
        var slot = fixture.Studio.LookMaps.Rows.Single(r => r.Zone == "face").Slots.Single(s => s.Map == "diffuse");
        slot.PickCommand.Execute(null);
        await tab.RunAsync().WaitAsync(Limit);
        Assert.False(tab.RunFailed, tab.RunStatus);

        tab.SelectTile("torso");
        // Not even the look's loose map is there any more: the run's own job says what it read.
        slot.ClearCommand.Execute(null);
        tab.History.First(h => h.Run.JobType == CleanupTabViewModel.CleanJobType).SendCommand.Execute(null);
        var item = Assert.Single(Assert.Single(fixture.Studio.SkinBuilder.Groups).Items);
        Assert.Equal("face-diffuse", item.Kind);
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
