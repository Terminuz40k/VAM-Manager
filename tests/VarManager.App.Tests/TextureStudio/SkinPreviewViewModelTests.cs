using System.Numerics;
using VarManager.App.TextureStudio;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Imaging;
using VarManager.Textures.Preview;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>T13-5: the preview view model over a procedural sphere and in-memory maps (no DAZ files, no UI thread).</summary>
public class SkinPreviewViewModelTests
{
    internal static PreviewMesh Sphere(int segments = 48, int rings = 24)
    {
        var positions = new List<float>();
        for (var r = 0; r <= rings; r++)
        {
            var lat = MathF.PI * r / rings - MathF.PI / 2;
            for (var s = 0; s <= segments; s++)
            {
                var lon = 2 * MathF.PI * s / segments;
                positions.AddRange([10 * MathF.Cos(lat) * MathF.Sin(lon), 10 * MathF.Sin(lat), 10 * MathF.Cos(lat) * MathF.Cos(lon)]);
            }
        }
        var tris = new List<int>();
        var uvs = new List<float>();
        void Corner(int r, int s)
        {
            tris.Add(r * (segments + 1) + s);
            uvs.Add((float)s / segments);
            uvs.Add((float)r / rings);
        }
        for (var r = 0; r < rings; r++)
        {
            for (var s = 0; s < segments; s++)
            {
                Corner(r, s); Corner(r, s + 1); Corner(r + 1, s + 1);
                Corner(r, s); Corner(r + 1, s + 1); Corner(r + 1, s);
            }
        }
        return PreviewMesh.Create([.. positions], [.. tris], [.. uvs], Enumerable.Repeat(PreviewPart.Face, tris.Count / 3).ToArray());
    }

    internal static byte[] Png(float r, float g, float b)
    {
        var image = new PlanarImage(16, 16, 3);
        Array.Fill(image.Planes[0], r);
        Array.Fill(image.Planes[1], g);
        Array.Fill(image.Planes[2], b);
        return ImageIO.EncodePng(image);
    }

    private static (SkinPreviewViewModel Model, List<string> Opened) Create(Dictionary<string, byte[]> files)
    {
        var opened = new List<string>();
        var model = new SkinPreviewViewModel(_ => Sphere(), url =>
        {
            lock (opened)
                opened.Add(url);
            return files.TryGetValue(url, out var bytes) ? new MemoryStream(bytes) : throw new FileNotFoundException($"{url} not found");
        });
        model.SetViewport(64, 64);
        return (model, opened);
    }

    private static double Mean(SkinPreviewFrame frame) =>
        Enumerable.Range(0, frame.Width * frame.Height).Average(i => (double)frame.Bgra[4 * i + 1]);

    [Fact]
    public async Task Maps_and_sliders_render_and_a_slider_change_reshades()
    {
        var (model, _) = Create(new() { ["d.png"] = Png(0.8f, 0.6f, 0.5f) });
        await model.SetSlotsAsync(new Dictionary<(SkinRegion, SkinMap), string> { [(SkinRegion.Face, SkinMap.Diffuse)] = "d.png" });
        await model.Idle;
        Assert.NotNull(model.Image);
        var before = Mean(model.LastFrame!);

        model.Shading = model.Shading with { DiffuseTextureOffset = -0.5f };
        await model.Idle;
        Assert.True(Mean(model.LastFrame!) < before);
        Assert.Null(model.Status);
    }

    [Fact]
    public async Task Loaded_maps_are_kept_when_another_slot_changes()
    {
        var (model, opened) = Create(new() { ["d.png"] = Png(0.8f, 0.6f, 0.5f), ["s.png"] = Png(0.3f, 0.3f, 0.3f) });
        var slots = new Dictionary<(SkinRegion, SkinMap), string> { [(SkinRegion.Face, SkinMap.Diffuse)] = "d.png" };
        await model.SetSlotsAsync(slots);
        slots[(SkinRegion.Face, SkinMap.Specular)] = "s.png";
        await model.SetSlotsAsync(slots);
        await model.Idle;
        Assert.Equal(["d.png", "s.png"], opened);
    }

    [Fact]
    public async Task A_slower_earlier_slot_change_does_not_replace_a_later_one()
    {
        using var release = new ManualResetEventSlim();
        var files = new Dictionary<string, byte[]> { ["slow.png"] = Png(0.1f, 0.1f, 0.1f), ["fast.png"] = Png(0.9f, 0.9f, 0.9f) };
        var model = new SkinPreviewViewModel(_ => Sphere(), url =>
        {
            if (url == "slow.png")
                release.Wait(TimeSpan.FromSeconds(30));
            return new MemoryStream(files[url]);
        });
        model.SetViewport(64, 64);
        var slow = model.SetSlotsAsync(new Dictionary<(SkinRegion, SkinMap), string> { [(SkinRegion.Face, SkinMap.Diffuse)] = "slow.png" });
        await model.SetSlotsAsync(new Dictionary<(SkinRegion, SkinMap), string> { [(SkinRegion.Face, SkinMap.Diffuse)] = "fast.png" });
        await model.Idle;
        var fast = Mean(model.LastFrame!);
        release.Set();
        await slow;
        await model.Idle;
        Assert.Equal(fast, Mean(model.LastFrame!));
    }

    [Fact]
    public async Task A_map_that_cannot_be_read_is_named_and_the_rest_still_renders()
    {
        var (model, _) = Create(new() { ["d.png"] = Png(0.8f, 0.6f, 0.5f) });
        await model.SetSlotsAsync(new Dictionary<(SkinRegion, SkinMap), string>
        {
            [(SkinRegion.Face, SkinMap.Diffuse)] = "d.png",
            [(SkinRegion.Face, SkinMap.Normal)] = "missing.png",
        });
        await model.Idle;
        Assert.NotNull(model.LastFrame);
        Assert.Contains("Normal", model.Status);
    }

    [Fact]
    public async Task A_preset_sets_the_sliders_and_its_slots()
    {
        var (model, opened) = Create(new() { ["Custom/x/faceD.png"] = Png(0.8f, 0.6f, 0.5f) });
        var preset = SkinPreset.Create("Female 1");
        preset.SetSkinNumber(SkinPreset.Gloss, 3.5f);
        preset.SetTextureUrl(SkinRegion.Face, SkinMap.Diffuse, "Custom/x/faceD.png");
        await model.LoadPresetAsync(preset);
        await model.Idle;
        Assert.Equal(3.5f, model.Shading.Gloss);
        Assert.Equal(SkinProfiles.VamDefault.Sliders[SkinPreset.SpecularFresnel], model.Shading.SpecularFresnel);
        Assert.Equal(["Custom/x/faceD.png"], opened);
    }

    [Fact]
    public async Task Orbit_zoom_and_framing_move_the_camera()
    {
        var (model, _) = Create([]);
        await model.SetSlotsAsync(new Dictionary<(SkinRegion, SkinMap), string>());
        await model.Idle;
        var start = model.Camera!;
        model.Orbit(30, 10);
        model.Zoom(0.5);
        await model.Idle;
        Assert.Equal(start.Yaw + 30, model.Camera!.Yaw, 3);
        Assert.Equal(start.Distance * 0.5f, model.Camera.Distance, 3);
        model.ShowFaceCommand.Execute(null);
        await model.Idle;
        Assert.Equal(Vector3.Zero.Y, model.Camera.Target.Y, 1);
    }

    [Fact]
    public async Task A_figure_that_cannot_load_says_why()
    {
        var model = new SkinPreviewViewModel(_ => throw new InvalidOperationException("no figure here"), _ => Stream.Null);
        await model.SetSlotsAsync(new Dictionary<(SkinRegion, SkinMap), string>());
        await model.Idle;
        Assert.Contains("no figure here", model.Status);
        Assert.Null(model.Image);
    }
}
