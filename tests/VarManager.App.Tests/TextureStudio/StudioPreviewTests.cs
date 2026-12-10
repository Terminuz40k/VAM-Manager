using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Fixtures;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using Xunit.Abstractions;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-3 previews: the panel's modes, the split slider, the light, zoom, stale renders that never show,
/// which files are before and after, and the renderer on real PNG files and through a tab's run.
/// Procedural images only.
/// </summary>
public class StudioPreviewTests(ITestOutputHelper output) : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly TempDirectory _temp = new();
    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
        _temp.Dispose();
    }

    private static BitmapSource Pixel(byte value) =>
        Frozen(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Gray8, null, new[] { value }, 1));

    private static T Frozen<T>(T f) where T : System.Windows.Freezable
    {
        f.Freeze();
        return f;
    }

    private static PreviewSources TwoTiles(string? strip = null) => new(
    [
        new PreviewTile("face", "Face", [new PreviewMapSource("diffuse", "faceD.png", "faceD_clean_aaaaaa.png"), new PreviewMapSource("normal", "faceN.png", null)]),
        new PreviewTile("torso", "Torso", [new PreviewMapSource("diffuse", "torsoD.png", null)]),
    ], strip, NormalConvention.DirectX);

    /// <summary>A renderer that records each request and answers at once with a 1 × 1 frame.</summary>
    private sealed class Recorder
    {
        public List<PreviewRequest> Requests { get; } = [];

        public PreviewFrame Render(PreviewRequest request, CancellationToken token)
        {
            lock (Requests)
                Requests.Add(request);
            return new PreviewFrame(Pixel(10), Pixel(200), null, TimeSpan.FromMilliseconds(3));
        }

        public PreviewRequest Last
        {
            get
            {
                lock (Requests)
                    return Requests[^1];
            }
        }

        public int Count
        {
            get
            {
                lock (Requests)
                    return Requests.Count;
            }
        }
    }

    [Fact]
    public async Task Modes_switch_and_the_seam_strip_is_offered_only_where_the_tab_has_one()
    {
        var plain = new StudioPreviewViewModel(hasSeamStrip: false, new Recorder().Render);
        Assert.Equal([PreviewModes.Compare, PreviewModes.Relit], plain.Modes.Select(m => m.Id));

        var recorder = new Recorder();
        var preview = new StudioPreviewViewModel(hasSeamStrip: true, recorder.Render);
        Assert.Equal([PreviewModes.Compare, PreviewModes.Relit, PreviewModes.SeamStrip], preview.Modes.Select(m => m.Id));
        Assert.True(preview.IsCompare);

        preview.Update(TwoTiles(strip: "neck-seam_strip_123456.png"));
        await preview.Pending.WaitAsync(Limit);
        Assert.Equal(PreviewModes.Compare, recorder.Last.Mode);
        Assert.Equal("face", recorder.Last.Tile?.Zone); // the tile with an after is chosen first
        Assert.Equal("diffuse", recorder.Last.Map);

        preview.SelectMode(PreviewModes.Relit);
        await preview.Pending.WaitAsync(Limit);
        Assert.True(preview.IsRelit);
        Assert.False(preview.IsCompare);
        Assert.Equal(PreviewModes.Relit, recorder.Last.Mode);
        Assert.Single(preview.Modes, m => m.IsSelected);

        preview.SelectMode(PreviewModes.SeamStrip);
        await preview.Pending.WaitAsync(Limit);
        Assert.True(preview.IsSeamStrip);
        Assert.Equal("neck-seam_strip_123456.png", recorder.Last.SeamStrip);
        Assert.Equal(3, preview.FramesShown);
    }

    [Fact]
    public async Task A_newer_render_cancels_the_older_and_only_the_newest_is_shown()
    {
        var firstStarted = new ManualResetEventSlim();
        var releaseFirst = new ManualResetEventSlim();
        CancellationToken firstToken = default;
        var calls = 0;
        PreviewFrame Render(PreviewRequest request, CancellationToken token)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstToken = token;
                firstStarted.Set();
                releaseFirst.Wait(Limit);
                // A render that ignores the cancel and finishes anyway: its frame must not show.
                return new PreviewFrame(Pixel(1), Pixel(1), null, TimeSpan.Zero);
            }
            return new PreviewFrame(Pixel(2), Pixel(2), null, TimeSpan.Zero);
        }

        var preview = new StudioPreviewViewModel(false, Render);
        preview.Update(TwoTiles());
        var first = preview.Pending;
        Assert.True(firstStarted.Wait(Limit));
        Assert.True(preview.IsRendering);

        preview.SetLight(30, 50); // compare mode on a diffuse: the light doesn't render again
        Assert.Same(first, preview.Pending);
        preview.SelectMode(PreviewModes.Relit); // a change that does
        Assert.True(firstToken.IsCancellationRequested);
        await preview.Pending.WaitAsync(Limit);
        releaseFirst.Set();
        await first.WaitAsync(Limit);

        Assert.Equal(1, preview.FramesShown);
        Assert.Equal(2, ((BitmapSource)preview.Before!).CopyPixelsByte()[0]);
        Assert.False(preview.IsRendering);
    }

    [Fact]
    public async Task The_split_slider_clamps_and_never_renders_again()
    {
        var recorder = new Recorder();
        var preview = new StudioPreviewViewModel(false, recorder.Render);
        preview.Update(TwoTiles());
        await preview.Pending.WaitAsync(Limit);
        var renders = recorder.Count;
        var changed = new List<string?>();
        preview.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal(0.5, preview.Split);
        preview.Split = 0.8;
        Assert.Equal(0.8, preview.Split);
        preview.Split = 1.7;
        Assert.Equal(1, preview.Split);
        preview.Split = -3;
        Assert.Equal(0, preview.Split);
        preview.Split = double.NaN;
        Assert.Equal(0.5, preview.Split);
        Assert.Contains(nameof(StudioPreviewViewModel.Split), changed);
        Assert.Equal(renders, recorder.Count);
    }

    [Fact]
    public async Task The_light_and_the_view_go_into_the_request()
    {
        var recorder = new Recorder();
        var preview = new StudioPreviewViewModel(false, recorder.Render);
        preview.Update(TwoTiles());
        preview.SelectMode(PreviewModes.Relit);
        await preview.Pending.WaitAsync(Limit);
        Assert.Equal(StudioPreviewViewModel.DefaultAzimuth, recorder.Last.Azimuth);
        Assert.Equal(StudioPreviewViewModel.DefaultElevation, recorder.Last.Elevation);

        preview.SetLight(-90, 2); // from the bottom, below the lowest light allowed
        await preview.Pending.WaitAsync(Limit);
        Assert.Equal(270, recorder.Last.Azimuth);
        Assert.Equal(StudioPreviewViewModel.MinElevation, recorder.Last.Elevation);
        Assert.Contains("from bottom", preview.LightText);

        preview.UseAlbedo = false;
        await preview.Pending.WaitAsync(Limit);
        Assert.False(recorder.Last.Albedo);

        preview.SetViewSize(800, 800);
        await preview.Pending.WaitAsync(Limit);
        Assert.Equal((800, 800), (recorder.Last.ViewWidth, recorder.Last.ViewHeight));

        // Zoom 4× about the top-left quarter point keeps that point under the pointer.
        preview.ZoomAt(4, 0.25, 0.25);
        await preview.Pending.WaitAsync(Limit);
        var r = recorder.Last.Rect;
        Assert.Equal(0.25, r.Width, 6);
        Assert.Equal(0.25, r.X + 0.25 * r.Width, 6);
        Assert.Equal("Zoom 4×", preview.ZoomText);
        preview.Pan(-10, -10); // dragged far: stops at the tile's edge
        Assert.Equal(1 - 0.25, preview.Region.X, 6);
        Assert.Equal(1 - 0.25, preview.Region.Y, 6);
        preview.ResetViewCommand.Execute(null);
        await preview.Pending.WaitAsync(Limit);
        Assert.Equal(PreviewRect.Whole, recorder.Last.Rect);
    }

    [Fact]
    public async Task An_update_keeps_the_tile_and_map_and_a_failed_render_is_a_line()
    {
        var fail = false;
        PreviewFrame Render(PreviewRequest r, CancellationToken t) =>
            fail ? throw new IOException("the file is gone") : new PreviewFrame(Pixel(5), null, null, TimeSpan.Zero);
        var preview = new StudioPreviewViewModel(false, Render);
        preview.Update(TwoTiles());
        preview.SelectTile("face");
        preview.SelectMap("normal");
        await preview.Pending.WaitAsync(Limit);
        preview.Update(TwoTiles());
        await preview.Pending.WaitAsync(Limit);
        Assert.Equal("face", preview.SelectedTile);
        Assert.Equal("normal", preview.SelectedMap);
        Assert.Contains("Before only", preview.Status);

        preview.SelectTile("torso");
        Assert.Equal("diffuse", preview.SelectedMap); // the torso has no normal map
        fail = true;
        preview.SelectMap("diffuse");
        preview.Render();
        await preview.Pending.WaitAsync(Limit);
        Assert.True(preview.HasMessage);
        Assert.Contains("the file is gone", preview.Message);

        preview.Update(PreviewSources.Empty);
        Assert.False(preview.HasTiles);
    }

    [Fact]
    public void After_is_the_end_of_the_chain_the_run_wrote_for_the_input()
    {
        string[] outputs =
        [
            @"C:\out\torsoD_tone_3fa91c.png",
            @"C:\out\torsoD_tone_3fa91c_neckseam_0b12de.png",
            @"C:\out\torsoD_tone_report_aaaaaa.png",
            @"C:\out\torsoDx_tone_111111.png",
            @"C:\out\faceN_nobrow_222222.png",
            @"C:\out\faceN_brows_333333.png",
            @"C:\out\face_clean_overlay_444444.png",
            @"C:\out\faceD_clean_555555.png",
        ];
        Assert.Equal(@"C:\out\torsoD_tone_3fa91c_neckseam_0b12de.png", PreviewSourceBuilder.AfterFor("torsoD", outputs));
        Assert.Equal(@"C:\out\faceN_brows_333333.png", PreviewSourceBuilder.AfterFor("faceN", outputs));
        Assert.Equal(@"C:\out\faceD_clean_555555.png", PreviewSourceBuilder.AfterFor("faceD", outputs));
        Assert.Null(PreviewSourceBuilder.AfterFor("limbsD", outputs));
        Assert.Equal("faceD", PreviewSourceBuilder.Stem(@"C:\lib\A.B.1.var:/Custom/Atom/Person/Textures/A/faceD.png"));

        var job = new JobFile { Type = "tone-match", Inputs = ["look/torsoD.png", "body/torsoD.png", "look/faceD.png"] };
        var known = new List<PreviewKnownMap>
        {
            new("body/torsoD.png", "torso", "diffuse"),
            new("look/torsoD.png", "torso", "diffuse"),
            new("look/faceD.png", "face", "diffuse"),
            new("look/faceN.png", "face", "normal"), // not read by the job: not shown
        };
        var sources = PreviewSourceBuilder.Build(job, known, [@"C:\out\torsoD_tone_3fa91c.png"]);
        Assert.Equal(["face", "torso"], sources.Tiles.Select(t => t.Zone));
        Assert.Equal("body/torsoD.png", sources.Tiles[1].Map("diffuse")!.Before);
        Assert.Equal(@"C:\out\torsoD_tone_3fa91c.png", sources.Tiles[1].Map("diffuse")!.After);
        Assert.Null(sources.Tiles[0].Map("normal"));
        Assert.Null(sources.SeamStrip);

        // Convert: tiles it wrote, after only.
        var convert = PreviewSourceBuilder.Build(new JobFile { Type = "convert", Inputs = ["skin/a.jpg"] }, [],
            [@"C:\out\Hana_torso_D_aaaaaa.png", @"C:\out\Hana_torso_N_bbbbbb.png", @"C:\out\Hana_face_D_cccccc.png", @"C:\out\Hana_review_dddddd.png"]);
        Assert.Equal(["face", "torso"], convert.Tiles.Select(t => t.Zone));
        Assert.Equal(["diffuse", "normal"], convert.Tiles[1].Maps.Select(m => m.Map));
        Assert.All(convert.Tiles.SelectMany(t => t.Maps), m => Assert.Null(m.Before));

        var strip = PreviewSourceBuilder.Build(job, known, [@"C:\out\neck-seam_strip_eeeeee.png"], "*neck-seam_strip*.png");
        Assert.Equal(@"C:\out\neck-seam_strip_eeeeee.png", strip.SeamStrip);
    }

    [Fact]
    public void The_renderer_shows_the_crop_and_lights_the_normal_map_as_the_sheets_do()
    {
        const int size = 64;
        var height = new float[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
                height[y * size + x] = MathF.Sin(x * 0.4f) * MathF.Cos(y * 0.3f);
        }
        var slopes = NormalSlopes.FromHeight(height, size, size, 4f);
        var normalFile = _temp.Combine("faceN.png");
        ImageIO.SavePng(NormalSlopes.Encode(slopes), normalFile);
        var diffuse = new PlanarImage(size, size, 3);
        for (var i = 0; i < size * size; i++)
        {
            diffuse[0][i] = 0.8f;
            diffuse[1][i] = (i % size) / (float)size;
            diffuse[2][i] = 0.4f;
        }
        var diffuseFile = _temp.Combine("faceD.png");
        ImageIO.SavePng(diffuse, diffuseFile);
        var tile = new PreviewTile("face", "Face", [new PreviewMapSource("diffuse", diffuseFile, null), new PreviewMapSource("normal", normalFile, normalFile)]);
        var cache = new PreviewImageCache();
        var renderer = new StudioPreviewRenderer(cache);
        var rect = new PreviewRect(0.25, 0.25, 0.5, 0.5);

        var compare = renderer.Render(new PreviewRequest(tile, PreviewModes.Compare, "diffuse", rect, 512, 512, 135, 35, true, NormalConvention.DirectX, null), default);
        Assert.Null(compare.After);
        var shown = compare.Before!;
        Assert.Equal(32, shown.PixelWidth); // 1:1: the crop is smaller than the view
        var loaded = ImageIO.Load(diffuseFile).Image;
        var expected = ImageIO.ToBitmap(SheetImages.Crop(loaded, 16, 16, 32, 32));
        Assert.Equal(expected.CopyPixelsByte(), shown.CopyPixelsByte());

        var relit = renderer.Render(new PreviewRequest(tile, PreviewModes.Relit, "diffuse", rect, 512, 512, 60, 30, true, NormalConvention.DirectX, null), default);
        var decoded = NormalSlopes.Decode(ImageIO.Load(normalFile).Image);
        var lit = Relight.Render(decoded, 60, loaded, new RelightOptions { ElevationDegrees = 30 });
        Assert.Equal(ImageIO.ToBitmap(SheetImages.Crop(lit, 16, 16, 32, 32)).CopyPixelsByte(), relit.Before!.CopyPixelsByte());
        Assert.Equal(relit.Before!.CopyPixelsByte(), relit.After!.CopyPixelsByte());

        // A light change decodes nothing again.
        var loads = cache.Loads;
        renderer.Render(new PreviewRequest(tile, PreviewModes.Relit, "diffuse", PreviewRect.Whole, 512, 512, 200, 50, false, NormalConvention.DirectX, null), default);
        Assert.Equal(loads, cache.Loads);

        var none = renderer.Render(new PreviewRequest(tile with { Maps = [tile.Maps[0]] }, PreviewModes.Relit, "diffuse", rect, 512, 512, 60, 30, true, NormalConvention.DirectX, null), default);
        Assert.Contains("no normal map", none.Message);
        var strip = renderer.Render(new PreviewRequest(tile, PreviewModes.SeamStrip, "diffuse", rect, 512, 512, 60, 30, true, NormalConvention.DirectX, null), default);
        Assert.Contains("Neck seam", strip.Message);
    }

    /// <summary>Stands in for the clean job: writes each map input back as <c>&lt;name&gt;_clean</c>, darker, as the real one names its maps.</summary>
    private sealed class FakeClean : IJobHandler
    {
        public string Type => CleanupTabViewModel.CleanJobType;

        public void Run(JobContext context)
        {
            foreach (var input in context.Inputs.Where(i => i.Source.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
            {
                var image = input.LoadImage().Image;
                foreach (var plane in image.Planes)
                {
                    for (var i = 0; i < plane.Length; i++)
                        plane[i] *= 0.5f;
                }
                context.Output.WritePng(input.Name + "_clean", image);
            }
        }
    }

    [Fact]
    public async Task A_tab_shows_before_then_after_its_run_and_renders_within_a_second()
    {
        var fixture = new StudioFixture(registry: new JobRegistry().Register(new FakeClean()));
        _fixtures.Add(fixture);
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        Assert.True(tab.CanBuild);
        await tab.Preview.Pending.WaitAsync(Limit);
        Assert.DoesNotContain(fixture.Studio.Cleanup.Preview.Modes, m => m.Id == PreviewModes.SeamStrip);
        Assert.Contains(fixture.Studio.BodySwap.Preview.Modes, m => m.Id == PreviewModes.SeamStrip);
        Assert.Equal("face", tab.Preview.SelectedTile);
        Assert.NotNull(tab.Preview.Before);
        Assert.Null(tab.Preview.After);

        await tab.RunAsync().WaitAsync(Limit);
        Assert.StartsWith("Done in ", tab.RunStatus);
        await WaitForAfter(tab.Preview);
        Assert.NotNull(tab.Preview.Before);
        var before = tab.Preview.Before!.CopyPixelsByte();
        var after = tab.Preview.After!.CopyPixelsByte();
        Assert.NotEqual(before, after);

        // Relit: the look's flat face normal map, before and after, lit over the diffuse; a light drag renders again.
        tab.Preview.SelectMode(PreviewModes.Relit);
        await tab.Preview.Pending.WaitAsync(Limit);
        Assert.NotNull(tab.Preview.After);
        var clock = Stopwatch.StartNew();
        tab.Preview.SetLight(10, 20);
        await tab.Preview.Pending.WaitAsync(Limit);
        clock.Stop();
        output.WriteLine($"Light change on a {StudioFixture.Size} px tile: {clock.Elapsed.TotalMilliseconds:0} ms (render {tab.Preview.LastRenderTime.TotalMilliseconds:0} ms)");
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1));
        Assert.Null(tab.Preview.Message);
    }

    private static async Task WaitForAfter(StudioPreviewViewModel preview)
    {
        var clock = Stopwatch.StartNew();
        while (preview.After is null && clock.Elapsed < Limit)
        {
            await preview.Pending;
            await Task.Delay(20);
        }
        Assert.NotNull(preview.After);
    }
}

internal static class BitmapPixels
{
    public static byte[] CopyPixelsByte(this BitmapSource bitmap)
    {
        var stride = (bitmap.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        return pixels;
    }
}
