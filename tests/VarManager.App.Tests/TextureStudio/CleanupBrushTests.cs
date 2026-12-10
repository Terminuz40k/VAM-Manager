using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-2b: the Cleanup tab's brushes. Painted masks are full-resolution byte arrays with a downscaled
/// preview; a stroke saves the mask as a PNG named by its content in the studio's masks folder (app
/// data), and the clean job reads it under its role. The masks are kept per look and tile in the
/// choices file, mirror through the 3D surface, and can be painted over a generated region. A stand-in
/// for the clean job (<see cref="CleanupReviewTests.FakeClean"/>) writes a fixed spot list.
/// </summary>
public class CleanupBrushTests : IDisposable
{
    private static readonly TimeSpan Limit = TextureStudioRunTests.Limit;

    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
        foreach (var folder in _cleanup)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>A rule file for the synthetic figure: a square patch round the face quad's centre (no DAZ landmarks needed).</summary>
    internal const string Rules = """
        {
          "landmarks": { "mid": { "method": "groupCentroid", "groups": [ "Face" ] } },
          "masks": [
            { "name": "test_patch", "tiles": [ "face" ], "regions": [ [ { "box": "mid", "lateral": [ 0, 0.6 ], "up": [ -0.6, 0.6 ] } ] ] }
          ]
        }
        """;

    private (StudioFixture Fixture, CleanupReviewTests.FakeClean Job, CleanupTabViewModel Tab) Arrange(StudioWork? work = null, bool symmetric = false)
    {
        var fake = new CleanupReviewTests.FakeClean();
        var root = symmetric ? SyntheticDaz.Write(Path.Combine(Path.GetTempPath(), "vm-daz-" + Guid.NewGuid().ToString("N")), symmetricFace: true) : null;
        var fixture = new StudioFixture(dazRoot: root, registry: new JobRegistry().Register(fake), work: work);
        _fixtures.Add(fixture);
        if (root is not null)
            _cleanup.Add(root);
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        Assert.True(tab.CanBuild, tab.ProblemsText);
        return (fixture, fake, tab);
    }

    private readonly List<string> _cleanup = [];

    private static async Task FindSpots(CleanupTabViewModel tab)
    {
        await tab.RunAsync().WaitAsync(Limit);
        Assert.True(tab.IsReviewing, tab.ProblemsText);
    }

    private static JobFile Job(CleanupTabViewModel tab) => JobFile.Parse(tab.JobJson);

    /// <summary>The job's mask inputs by role (the images after the maps).</summary>
    private static Dictionary<string, string> MaskInputs(JobFile job)
    {
        var roles = job.Parameters["roles"]!.GetValue<string>().Split(',');
        var result = new Dictionary<string, string>();
        for (var k = 0; k < roles.Length; k++)
        {
            if (roles[k] is MaskRoles.Fix or MaskRoles.Hair or MaskRoles.Protect or MaskRoles.Region or CleanupTabViewModel.HairAreaRole)
                result[roles[k]] = job.Inputs[2 + k];
        }
        return result;
    }

    private static byte[] Png(string path) => PaintedMask.FromPlane(ImageIO.Load(path).Image[0]);

    private static bool Painted(CleanupTabViewModel tab, string role, int x, int y) =>
        tab.Layer(role).Mask!.Values[y * tab.MaskResolution + x] == 255;

    // ---- The mask itself ----------------------------------------------------------------------

    [Fact]
    public void A_stamp_paints_a_disc_and_the_preview_follows_and_an_undo_puts_it_back()
    {
        var mask = new PaintedMask(2048);
        Assert.Equal(1024, mask.PreviewSize);
        mask.TakeDirty();

        mask.BeginStroke();
        mask.Stamp(100.5, 200.5, 10, erase: false);
        mask.Line(100.5, 200.5, 300.5, 200.5, 10, erase: false);
        var edit = mask.EndStroke();

        Assert.NotNull(edit);
        Assert.Equal(255, mask.Values[200 * 2048 + 100]);
        Assert.Equal(255, mask.Values[200 * 2048 + 200]);
        Assert.Equal(255, mask.Values[209 * 2048 + 150]);
        Assert.Equal(0, mask.Values[211 * 2048 + 150]);
        Assert.Equal(0, mask.Values[200 * 2048 + 312]);
        // The preview is the mean of each 2x2 block, kept in step, and only the stroke's part is dirty.
        Assert.Equal(255, mask.Preview[100 * 1024 + 75]);
        Assert.Equal(0, mask.Preview[0]);
        var dirty = mask.TakeDirty();
        Assert.InRange(dirty.X0, 40, 46);
        Assert.InRange(dirty.X1, 155, 160);
        Assert.True(mask.TakeDirty().IsEmpty);

        edit!.Undo();
        Assert.False(mask.HasPaint);
        Assert.Equal(0, mask.Preview[100 * 1024 + 75]);
    }

    [Fact]
    public void The_eraser_rubs_out_and_a_stroke_that_changes_nothing_is_no_step()
    {
        var mask = new PaintedMask(64);
        mask.Stamp(32, 32, 6, erase: false);
        mask.BeginStroke();
        mask.Stamp(32, 32, 3, erase: true);
        Assert.NotNull(mask.EndStroke());
        Assert.Equal(0, mask.Values[32 * 64 + 32]);
        Assert.Equal(255, mask.Values[32 * 64 + 37]);

        mask.BeginStroke();
        mask.Stamp(5, 60, 2, erase: true);
        Assert.Null(mask.EndStroke());
    }

    [Fact]
    public void A_mask_file_is_named_by_its_content_and_never_rewritten()
    {
        using var temp = new VarManager.Fixtures.TempDirectory();
        var values = new byte[32 * 32];
        values[5] = 255;
        var name = MaskFiles.Save(temp.Path, "fix", 32, values);
        var path = Path.Combine(temp.Path, name);
        var written = File.GetLastWriteTimeUtc(path);
        File.SetLastWriteTimeUtc(path, written.AddMinutes(-5));

        Assert.Matches("^fix_[0-9a-f]{16}\\.png$", name);
        Assert.Equal(name, MaskFiles.Save(temp.Path, "fix", 32, values));
        Assert.Equal(written.AddMinutes(-5), File.GetLastWriteTimeUtc(path));
        Assert.Equal(values, MaskFiles.Load(path, 32));
        values[6] = 255;
        Assert.NotEqual(name, MaskFiles.NameFor("fix", 32, values));
        // A painting made at another size is resampled.
        Assert.Equal(64 * 64, MaskFiles.Load(path, 64).Length);
    }

    [Fact]
    public void An_empty_or_damaged_file_under_the_hash_name_is_written_again()
    {
        using var temp = new VarManager.Fixtures.TempDirectory();
        var values = new byte[32 * 32];
        values[40] = 255;
        var path = Path.Combine(temp.Path, MaskFiles.NameFor("protect", 32, values));

        File.WriteAllBytes(path, []);
        MaskFiles.Save(temp.Path, "protect", 32, values);
        Assert.Equal(values, MaskFiles.Load(path, 32));

        File.WriteAllText(path, "not a png");
        MaskFiles.Save(temp.Path, "protect", 32, values);
        Assert.Equal(values, MaskFiles.Load(path, 32));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    // ---- The tab --------------------------------------------------------------------------------

    [Fact]
    public async Task Brush_masks_go_into_the_clean_job_and_reload_with_the_look()
    {
        var (fixture, fake, tab) = Arrange();
        await FindSpots(tab);
        Assert.Equal(StudioFixture.Size, tab.MaskResolution);

        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.BrushSize = 10;
        tab.Paint((60, 60), (90, 60));
        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.Paint((200, 200));
        tab.SelectTool(CleanupTabViewModel.Tools.Region);
        tab.Paint((150, 40), (150, 90));
        await tab.Pending.WaitAsync(Limit);

        // The clean job reads each painted layer as a PNG in the studio's masks folder, named by its content.
        var job = Job(tab);
        Assert.Equal("diffuse,normal,specular,gloss,fix,protect,region", job.Parameters["roles"]!.GetValue<string>());
        var masks = MaskInputs(job);
        foreach (var (role, input) in masks)
        {
            Assert.Equal(fixture.Paths.CleanupMasksFolder, Path.GetDirectoryName(input));
            Assert.Matches($"^{role}_[0-9a-f]{{16}}\\.png$", Path.GetFileName(input));
            Assert.Equal(tab.Layer(role).Mask!.Values, Png(input));
        }
        Assert.True(Png(masks["fix"])[60 * 256 + 75] == 255);
        Assert.True(Png(masks["protect"])[200 * 256 + 200] == 255);
        // The masks are never in the detect job: painting doesn't make the spots be found again.
        Assert.True(tab.IsReviewing);

        await tab.RunAsync().WaitAsync(Limit);
        Assert.Equal(MaskInputs(fake.Jobs[^1]), masks);

        // A new start of the app over the same data folder: the same masks, the same job.
        var again = await Restart(fixture, fake);
        Assert.Equal(tab.Layer("fix").Mask!.Values, again.Layer("fix").Mask!.Values);
        Assert.Equal(tab.Layer("protect").Mask!.Values, again.Layer("protect").Mask!.Values);
        Assert.Equal(tab.JobJson, again.JobJson);
        var stored = new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(fixture.Studio.Look!.Key, "face");
        Assert.Equal(["fix", "protect", "region"], stored.Select(m => m.Role));
        Assert.All(stored, m => Assert.Equal(StudioFixture.Size, m.Resolution));
    }

    [Fact]
    public async Task Masks_are_kept_per_look_and_tile()
    {
        var (fixture, _, tab) = Arrange();
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.Paint((60, 60));
        await tab.Pending.WaitAsync(Limit);

        tab.SelectTile("torso");
        await tab.Pending.WaitAsync(Limit);
        Assert.False(tab.Layer("fix").HasPaint);

        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Tan");
        await tab.Pending.WaitAsync(Limit);
        Assert.False(tab.Layer("fix").HasPaint);

        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Hana");
        tab.SelectTile("face");
        await tab.Pending.WaitAsync(Limit);
        Assert.True(Painted(tab, "fix", 60, 60));
    }

    [Fact]
    public async Task Undo_puts_back_the_last_stroke_and_the_job_follows()
    {
        var (_, _, tab) = Arrange();
        await FindSpots(tab);
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.Paint((60, 60));
        tab.Paint((120, 120));
        await tab.Pending.WaitAsync(Limit);
        var two = MaskInputs(Job(tab))["fix"];

        tab.UndoCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.True(Painted(tab, "fix", 60, 60));
        Assert.False(Painted(tab, "fix", 120, 120));
        Assert.NotEqual(two, MaskInputs(Job(tab))["fix"]);

        tab.UndoCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.False(tab.Layer("fix").HasPaint);
        Assert.False(MaskInputs(Job(tab)).ContainsKey("fix"));
        Assert.False(tab.CanUndo);
        // The earlier file is still there: a job that ran with it can run again.
        Assert.True(File.Exists(two));
    }

    [Fact]
    public async Task The_eraser_rubs_out_every_layer_under_it()
    {
        var (_, _, tab) = Arrange();
        tab.BrushSize = 20;
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.Paint((60, 60));
        tab.SelectTool(CleanupTabViewModel.Tools.Region);
        tab.Paint((65, 66));
        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.Paint((70, 60));
        tab.SelectTool(CleanupTabViewModel.Tools.Eraser);
        tab.BrushSize = 6;
        tab.Paint((65, 60));
        await tab.Pending.WaitAsync(Limit);

        Assert.False(Painted(tab, "fix", 65, 60));
        Assert.False(Painted(tab, "protect", 65, 60));
        Assert.False(Painted(tab, "region", 65, 60));
        Assert.True(Painted(tab, "fix", 55, 60));
        Assert.True(Painted(tab, "protect", 76, 60));
        Assert.True(Painted(tab, "region", 65, 72));
        // The eraser leaves the brush it followed as the layer Mirror and Clear act on.
        Assert.Equal("protect", tab.ActiveLayer.Role);

        // One undo puts back what the eraser took from every layer.
        tab.UndoCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.True(Painted(tab, "fix", 65, 60));
        Assert.True(Painted(tab, "protect", 65, 60));
        Assert.True(Painted(tab, "region", 65, 60));
    }

    [Fact]
    public async Task A_stroke_is_stored_at_once_so_a_quick_look_change_keeps_it()
    {
        var work = new HeldWork();
        var (fixture, _, tab) = Arrange(work);
        work.Held = true;
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.Paint((60, 60));

        // The refresh hasn't run, yet the painting is in its file and named in the choices.
        var stored = Assert.Single(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(fixture.Studio.Look!.Key, "face"));
        Assert.Equal(255, Png(Path.Combine(fixture.Paths.CleanupMasksFolder, stored.File))[60 * 256 + 60]);

        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Tan");
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Hana");
        work.ReleaseAll();
        await tab.Pending.WaitAsync(Limit);

        Assert.True(Painted(tab, "fix", 60, 60));
    }

    [Fact]
    public async Task The_view_maps_the_pointer_to_texels_of_the_full_tile_before_and_after_the_spots_are_found()
    {
        // A 4096 diffuse: the tile view shows a 2048 preview, the masks are 4096.
        var fake = new BigClean();
        var fixture = new StudioFixture(registry: new JobRegistry().Register(fake), faceDiffuse: _ => StudioFixture.Grey(BigClean.Size, 0.6f));
        _fixtures.Add(fixture);
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        Assert.True(tab.CanBuild, tab.ProblemsText);
        Assert.Equal(2048, ((BitmapSource)tab.TileImage!).PixelWidth);
        Assert.Equal(BigClean.Size, tab.MaskResolution);

        Assert.Equal(BigClean.Size, tab.Resolution);
        CheckMapping(tab, 1000);
        await FindSpots(tab);
        Assert.Equal(BigClean.Size, tab.Resolution);
        CheckMapping(tab, 3000);

        // An image saved at 72 dpi is 2048 pixels, not 2731 DIPs: with no resolution the view counts pixels.
        var odd = BitmapSource.Create(2048, 2048, 72, 72, PixelFormats.Gray8, null, new byte[2048 * 2048], 2048);
        odd.Freeze();
        var centre = OnSta(() =>
        {
            var view = new TileView { Source = odd };
            view.Measure(new Size(400, 400));
            view.Arrange(new Rect(0, 0, 400, 400));
            return view.ToTexels(new Point(200, 200));
        });
        Assert.Equal(1024, centre.X, 3);
        Assert.Equal(1024, centre.Y, 3);
    }

    /// <summary>
    /// Maps view points to texels through a TileView the way the screen binds it (the tab's image and
    /// resolution), paints there, and checks the stroke lands on that texel of the full-size mask.
    /// </summary>
    private static void CheckMapping(CleanupTabViewModel tab, int at)
    {
        var (centre, point) = OnSta(() =>
        {
            var view = new TileView { Source = tab.TileImage, Resolution = tab.Resolution };
            view.Measure(new Size(400, 400));
            view.Arrange(new Rect(0, 0, 400, 400));
            return (view.ToTexels(new Point(200, 200)), view.ToTexels(new Point(at / (double)BigClean.Size * 400, at / (double)BigClean.Size * 400)));
        });
        Assert.Equal(BigClean.Size / 2, centre.X, 3);
        Assert.Equal(BigClean.Size / 2, centre.Y, 3);
        Assert.Equal(at, point.X, 3);
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.BrushSize = 8;
        tab.Paint((point.X, point.Y));
        Assert.True(Painted(tab, "fix", at, at));
        Assert.False(Painted(tab, "fix", at / 2, at / 2));
    }

    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "the view check didn't finish");
        if (failure is not null)
            throw new Xunit.Sdk.XunitException($"view check failed: {failure}");
        return result;
    }

    /// <summary>Stands in for the clean job on a 4096 tile: the spot list is in texels of 4096.</summary>
    private sealed class BigClean : IJobHandler
    {
        public const int Size = 4096;

        public string Type => CleanupTabViewModel.CleanJobType;

        public void Run(JobContext context)
        {
            if (!context.Parameters.GetBool("detectOnly", false))
                return;
            context.Output.Write("face_clean_candidates", ".json", System.Text.Encoding.UTF8.GetBytes($$"""
                { "schemaVersion": 1, "tile": "face", "resolution": {{Size}}, "detectOnly": true,
                  "candidates": [ { "id": "face-d0001", "task": "blemish", "source": "diffuse", "channel": "L", "enabled": true, "score": 3,
                    "x": 2000, "y": 2100, "box": { "x": 1990, "y": 2090, "width": 20, "height": 20 }, "areaPx": 300, "radiusPx": 10 } ] }
                """));
        }
    }

    [Fact]
    public async Task A_fix_mask_alone_is_enough_to_clean_when_every_spot_is_unticked()
    {
        var (_, _, tab) = Arrange();
        await FindSpots(tab);
        tab.UntickAllCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.False(tab.CanBuild);

        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.Paint((60, 60));
        await tab.Pending.WaitAsync(Limit);
        Assert.False(tab.CanBuild); // protecting alone cleans nothing

        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.Paint((120, 120));
        await tab.Pending.WaitAsync(Limit);
        Assert.True(tab.CanBuild, tab.ProblemsText);
    }

    [Fact]
    public async Task Run_right_after_a_stroke_waits_for_the_job_with_the_stroke()
    {
        var work = new HeldWork();
        var (_, fake, tab) = Arrange(work);
        await FindSpots(tab);

        work.Held = true;
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.Paint((60, 60));
        Assert.True(tab.IsRefreshing);
        Assert.False(tab.RunCommand.CanExecute(null));
        var run = tab.RunAsync();
        Assert.False(run.IsCompleted);

        work.ReleaseAll();
        await run.WaitAsync(Limit);

        var ran = MaskInputs(fake.Jobs[^1]);
        Assert.True(ran.ContainsKey("fix"));
        Assert.Equal(255, Png(ran["fix"])[60 * 256 + 60]);
    }

    [Fact]
    public async Task Mirror_copies_the_painting_to_the_other_side_of_the_body()
    {
        var (_, _, tab) = Arrange(symmetric: true);
        await FindSpots(tab);
        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.BrushSize = 12;
        tab.Paint((70, 128));
        await tab.Pending.WaitAsync(Limit);
        Assert.False(Painted(tab, "protect", 186, 128));

        tab.MirrorCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);

        // The face quad runs from x −2.5 to 2.5 cm across UV 0.1 to 0.9: texel x mirrors to 256 − x.
        Assert.Null(tab.MaskNotice);
        Assert.True(Painted(tab, "protect", 70, 128));
        Assert.True(Painted(tab, "protect", 186, 128));
        Assert.False(Painted(tab, "protect", 128, 128));
        Assert.Equal(255, Png(MaskInputs(Job(tab)).GetValueOrDefault("protect") ?? throw new Xunit.Sdk.XunitException("no protect input"))[128 * 256 + 186]);

        // The mirror is one step to undo.
        tab.UndoCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.False(Painted(tab, "protect", 186, 128));
        Assert.True(Painted(tab, "protect", 70, 128));
    }

    [Fact]
    public async Task Painting_over_a_generated_region_adds_subtracts_or_replaces()
    {
        var (fixture, _, tab) = Arrange(symmetric: true);
        var rules = fixture.Combine("rules.json");
        File.WriteAllText(rules, Rules);
        tab.RegionRules = rules;
        Assert.Contains("test_patch", tab.RegionChoices);
        await FindSpots(tab);

        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.ActiveLayer.Region = "test_patch";
        await tab.Pending.WaitAsync(Limit);
        Assert.True(tab.CanBuild, tab.ProblemsText);
        Assert.NotNull(tab.ActiveLayer.RegionPreview);
        // The patch: ±0.6 cm round the face's centre, 0.8 × 256 / 5 ≈ 41 texels a cm: about 128 ± 24.
        var region = Png(MaskInputs(Job(tab))["fix"]);
        Assert.Equal(255, region[128 * 256 + 128]);
        Assert.Equal(255, region[110 * 256 + 145]);
        Assert.Equal(0, region[128 * 256 + 160]);

        // Add: the region and the painting.
        tab.BrushSize = 8;
        tab.Paint((40, 40));
        await tab.Pending.WaitAsync(Limit);
        var added = Png(MaskInputs(Job(tab))["fix"]);
        Assert.Equal((255, 255), (added[128 * 256 + 128], added[40 * 256 + 40]));

        // Subtract: the region without the painting.
        tab.ActiveLayer.Op = MaskOps.Subtract;
        tab.Paint((128, 128));
        await tab.Pending.WaitAsync(Limit);
        var subtracted = Png(MaskInputs(Job(tab))["fix"]);
        Assert.Equal((0, 255, 0), (subtracted[128 * 256 + 128], subtracted[110 * 256 + 145], subtracted[40 * 256 + 40]));

        // Replace: the painting alone.
        tab.ActiveLayer.Op = MaskOps.Replace;
        await tab.Pending.WaitAsync(Limit);
        var replaced = Png(MaskInputs(Job(tab))["fix"]);
        Assert.Equal((255, 255, 0), (replaced[128 * 256 + 128], replaced[40 * 256 + 40], replaced[110 * 256 + 145]));

        // The region and op are kept with the painting.
        var stored = Assert.Single(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(fixture.Studio.Look!.Key, "face"));
        Assert.Equal(("test_patch", "replace"), (stored.Region, stored.Op));
    }

    /// <summary>
    /// T7-6: a hair layer over a generated region never makes the region the fill mask. The region
    /// goes to the job as a hair area (only the strands inside it are filled); a painting added to
    /// it is a hair mask of its own (filled as painted); replace sends the painting alone as hair.
    /// </summary>
    [Fact]
    public async Task A_hair_layer_over_a_region_sends_the_region_as_a_hair_area_not_as_hair()
    {
        var (fixture, _, tab) = Arrange(symmetric: true);
        var rules = fixture.Combine("rules.json");
        File.WriteAllText(rules, Rules);
        tab.RegionRules = rules;
        await FindSpots(tab);

        tab.SelectTool(CleanupTabViewModel.Tools.Hair);
        tab.ActiveLayer.Region = "test_patch";
        await tab.Pending.WaitAsync(Limit);
        Assert.True(tab.CanBuild, tab.ProblemsText);
        var inputs = MaskInputs(Job(tab));
        Assert.DoesNotContain(MaskRoles.Hair, inputs.Keys);
        var area = Png(inputs[CleanupTabViewModel.HairAreaRole]);
        Assert.Equal((255, 0), (area[128 * 256 + 128], area[128 * 256 + 160]));

        // Add: the painting is a hair mask of its own; the area holds the region and the painting.
        tab.BrushSize = 8;
        tab.Paint((40, 40));
        await tab.Pending.WaitAsync(Limit);
        inputs = MaskInputs(Job(tab));
        var hair = Png(inputs[MaskRoles.Hair]);
        Assert.Equal((255, 0), (hair[40 * 256 + 40], hair[128 * 256 + 128]));
        area = Png(inputs[CleanupTabViewModel.HairAreaRole]);
        Assert.Equal((255, 255), (area[128 * 256 + 128], area[40 * 256 + 40]));

        // Subtract: the area only, without the painting.
        tab.ActiveLayer.Op = MaskOps.Subtract;
        await tab.Pending.WaitAsync(Limit);
        inputs = MaskInputs(Job(tab));
        Assert.DoesNotContain(MaskRoles.Hair, inputs.Keys);
        Assert.Contains(CleanupTabViewModel.HairAreaRole, inputs.Keys);

        // Replace: the painting alone, as hair.
        tab.ActiveLayer.Op = MaskOps.Replace;
        await tab.Pending.WaitAsync(Limit);
        inputs = MaskInputs(Job(tab));
        Assert.DoesNotContain(CleanupTabViewModel.HairAreaRole, inputs.Keys);
        hair = Png(inputs[MaskRoles.Hair]);
        Assert.Equal((255, 0), (hair[40 * 256 + 40], hair[128 * 256 + 128]));
    }

    [Fact]
    public async Task A_painted_mask_that_cant_be_read_is_named_and_starts_empty()
    {
        var (fixture, fake, tab) = Arrange();
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.Paint((60, 60));
        await tab.Pending.WaitAsync(Limit);
        var file = Directory.GetFiles(fixture.Paths.CleanupMasksFolder, "fix_*.png").Single();
        File.WriteAllText(file, "not a png");

        var again = await Restart(fixture, fake);

        Assert.Contains(file, again.MaskNotice);
        Assert.False(again.Layer("fix").HasPaint);
        Assert.True(File.Exists(file));

        // The stored entry still names the file after another refresh and a save of another layer.
        again.Refresh();
        await again.Pending.WaitAsync(Limit);
        again.SelectTool(CleanupTabViewModel.Tools.Protect);
        again.Paint((200, 200));
        await again.Pending.WaitAsync(Limit);
        var stored = new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(fixture.Studio.Look!.Key, "face");
        Assert.Equal(Path.GetFileName(file), stored.Single(m => m.Role == "fix").File);
        Assert.Contains(stored, m => m.Role == "protect");

        // Painting that layer is the user's choice: then it names the new painting.
        again.SelectTool(CleanupTabViewModel.Tools.Fix);
        again.Paint((30, 30));
        stored = new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(fixture.Studio.Look!.Key, "face");
        Assert.NotEqual(Path.GetFileName(file), stored.Single(m => m.Role == "fix").File);
    }

    /// <summary>A new start of the app over the fixture's data folder: Hana picked, Cleanup on the face.</summary>
    private static async Task<CleanupTabViewModel> Restart(StudioFixture fixture, CleanupReviewTests.FakeClean fake)
    {
        var studio = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<ImageSource?>(null), fixture.Paths,
            work: StudioWork.Inline, registry: new JobRegistry().Register(fake));
        studio.SetDazScan(fixture.Daz);
        await studio.ReloadAsync().WaitAsync(Limit);
        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Hana");
        studio.SelectedTab = studio.Cleanup;
        studio.Cleanup.SelectTile("face");
        await studio.Cleanup.Pending.WaitAsync(Limit);
        return studio.Cleanup;
    }

    /// <summary>Disk work that, while <see cref="Held"/>, waits until the test releases it (as on the thread pool).</summary>
    private sealed class HeldWork : StudioWork
    {
        private readonly Queue<Action> _held = new();

        public bool Held { get; set; }

        public override Task<T> Run<T>(Func<T> work)
        {
            if (!Held)
                return Inline.Run(work);
            var done = new TaskCompletionSource<T>();
            _held.Enqueue(() =>
            {
                try
                {
                    done.SetResult(work());
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            });
            return done.Task;
        }

        public void ReleaseAll()
        {
            Held = false;
            while (_held.Count > 0)
                _held.Dequeue()();
        }
    }
}
