using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Fixtures;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T9-3 (CLAUDE.md "Visual review"): the preview panel rendered offscreen with
/// RenderTargetBitmap from its real XAML template, over procedural maps in a temp folder, plus a relit
/// crop of a real sample diffuse (with a normal map made from its luminance: the samples hold no
/// tangent-space normal map). Writes PNGs to out/review/T9-3/ only when VM_REVIEW is set.
/// </summary>
[Collection(LargeImages.Name)]
public class StudioPreviewReview
{
    private sealed class ReviewFactAttribute : FactAttribute
    {
        public ReviewFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
                Skip = "Review output: set VM_REVIEW=1 to write it.";
        }
    }

    [ReviewFact]
    public void Write_review_sheets()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Run();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(5)));
        if (failure is not null)
            throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("repo root not found");
    }

    private static void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (Application.Current is null)
            _ = new Application();
        Application.Current!.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(TextureStudioView).Assembly.GetName().Name};component/Themes/Shell.xaml") });
        var studioView = new TextureStudioView();

        var outDir = Path.Combine(RepoRoot(), "out", "review", "T9-3");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();

        // Procedural tile: skin-coloured diffuse with dark spots and a bumpy relief; the "after" has the spots
        // and their bumps removed, as a cleanup would.
        const int size = 1024;
        var (beforeD, afterD, beforeN, afterN) = Procedural(size);
        string Save(string name, PlanarImage image)
        {
            var path = temp.Combine(name);
            ImageIO.SavePng(image, path);
            return path;
        }
        var tile = new PreviewTile("face", "Face",
        [
            new PreviewMapSource("diffuse", Save("faceD.png", beforeD), Save("faceD_clean_aaaaaa.png", afterD)),
            new PreviewMapSource("normal", Save("faceN.png", beforeN), Save("faceN_clean_bbbbbb.png", afterN)),
        ]);
        var strip = Save("neck-seam_strip_cccccc.png", Strip());
        var renderer = new StudioPreviewRenderer(new PreviewImageCache());
        var preview = new StudioPreviewViewModel(true, renderer.Render);
        var host = new ContentControl { Content = preview, Width = 760, Background = Brushes.White };
        host.Resources.MergedDictionaries.Add(studioView.Resources);
        var root = new Border { Background = Brushes.White, Padding = new Thickness(12), Child = host };

        preview.Update(new PreviewSources([tile], strip, NormalConvention.DirectX));
        Snap(root, preview, Path.Combine(outDir, "panel_compare_diffuse.png"));

        preview.SelectMap("normal");
        preview.Split = 0.35;
        Snap(root, preview, Path.Combine(outDir, "panel_compare_normal.png"));

        preview.SelectMode(PreviewModes.Relit);
        preview.UseAlbedo = false;
        preview.SetLight(135, 30);
        preview.Split = 0.5;
        Snap(root, preview, Path.Combine(outDir, "panel_relit_grey.png"));

        preview.UseAlbedo = true;
        preview.ZoomAt(4, 0.12, 0.07);
        preview.SetLight(20, 25);
        Snap(root, preview, Path.Combine(outDir, "panel_relit_albedo_zoom4.png"));

        preview.ZoomAt(8, 0.5, 0.5);
        Snap(root, preview, Path.Combine(outDir, "panel_relit_zoom32_texels.png"));

        preview.SelectMode(PreviewModes.SeamStrip);
        Snap(root, preview, Path.Combine(outDir, "panel_seam_strip.png"));

        // A run that changed only the diffuse (a tone match): Relit lights the same relief over the new colour.
        var toned = afterD.Clone();
        foreach (var plane in toned.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] *= 0.7f;
        }
        var diffuseOnly = new StudioPreviewViewModel(false, renderer.Render);
        var host4 = new ContentControl { Content = diffuseOnly, Width = 760 };
        host4.Resources.MergedDictionaries.Add(studioView.Resources);
        var root4 = new Border { Background = Brushes.White, Padding = new Thickness(12), Child = host4 };
        diffuseOnly.Update(new PreviewSources([new PreviewTile("torso", "Torso",
            [new PreviewMapSource("diffuse", tile.Maps[0].After, Save("torsoD_tone_dddddd.png", toned)), new PreviewMapSource("normal", tile.Maps[1].After, null)])],
            null, NormalConvention.DirectX));
        diffuseOnly.SelectMode(PreviewModes.Relit);
        diffuseOnly.SetLight(60, 30);
        Snap(root4, diffuseOnly, Path.Combine(outDir, "panel_relit_diffuse_only.png"));

        // Before only (no run yet), and Convert's after only.
        var noRun = new StudioPreviewViewModel(false, renderer.Render);
        var host2 = new ContentControl { Content = noRun, Width = 760 };
        host2.Resources.MergedDictionaries.Add(studioView.Resources);
        var root2 = new Border { Background = Brushes.White, Padding = new Thickness(12), Child = host2 };
        noRun.Update(new PreviewSources([tile with { Maps = [.. tile.Maps.Select(m => m with { After = null })] }], null, NormalConvention.DirectX));
        Snap(root2, noRun, Path.Combine(outDir, "panel_before_only.png"));

        // A real sample: the reference face diffuse with a pseudo normal map from its luminance, relit 1:1 on a brow.
        if (Samples.Root is { } samples && File.Exists(Path.Combine(samples, "Genesis2female", "Diffuse", "FaceD.jpg")))
        {
            var faceFile = Path.Combine(samples, "Genesis2female", "Diffuse", "FaceD.jpg");
            var face = ImageIO.Load(faceFile).Image;
            int w = face.Width, h = face.Height;
            var luminance = new float[w * h];
            for (var i = 0; i < luminance.Length; i++)
                luminance[i] = 0.2126f * face[0][i] + 0.7152f * face[1][i] + 0.0722f * face[2][i];
            var normalFile = Save("sample_N.png", NormalSlopes.Encode(NormalSlopes.FromHeight(luminance, w, h, 3f)));
            var real = new PreviewTile("face", "Face", [new PreviewMapSource("diffuse", faceFile, null), new PreviewMapSource("normal", normalFile, null)]);
            var sample = new StudioPreviewViewModel(false, renderer.Render);
            var host3 = new ContentControl { Content = sample, Width = 760 };
            host3.Resources.MergedDictionaries.Add(studioView.Resources);
            var root3 = new Border { Background = Brushes.White, Padding = new Thickness(12), Child = host3 };
            sample.Update(new PreviewSources([real], null, NormalConvention.DirectX));
            sample.SelectMode(PreviewModes.Relit);
            sample.SetLight(150, 30);
            Snap(root3, sample, Path.Combine(outDir, "sample_relit_whole.png"));
            // The left brow at 1:1 or closer (zoom so the crop is at most the view's size).
            sample.ZoomAt(w / 512.0, 0.36, 0.47);
            Snap(root3, sample, Path.Combine(outDir, "sample_relit_brow.png"));
            // The renderer's own crop, without the panel, as a texture-sized image.
            var crop = renderer.Render(sample.Request() with { ViewWidth = 1024, ViewHeight = 1024 }, default);
            Encode(crop.Before!, Path.Combine(outDir, "sample_relit_brow_crop.png"));
        }
    }

    private static void Snap(FrameworkElement root, StudioPreviewViewModel preview, string path)
    {
        // Lay out (the view reports its size, which may ask for a render), then wait for the newest render.
        for (var pass = 0; pass < 3; pass++)
        {
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(root.DesiredSize));
            root.UpdateLayout();
            Pump(preview.Pending);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        Encode(bitmap, path);
    }

    private static void Pump(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        // Let the render's continuation (posted to this dispatcher) run.
        var drain = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => drain.Continue = false);
        Dispatcher.PushFrame(drain);
    }

    private static void Encode(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static (PlanarImage BeforeD, PlanarImage AfterD, PlanarImage BeforeN, PlanarImage AfterN) Procedural(int size)
    {
        var random = new Random(7);
        var spots = Enumerable.Range(0, 40).Select(_ => (X: random.Next(size), Y: random.Next(size), R: 3 + random.Next(14))).ToList();
        var beforeD = new PlanarImage(size, size, 3);
        var afterD = new PlanarImage(size, size, 3);
        var heightBefore = new float[size * size];
        var heightAfter = new float[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = y * size + x;
                var pores = 0.04f * MathF.Sin(x * 0.9f) * MathF.Sin(y * 1.1f) + 0.02f * (float)random.NextDouble();
                var r = 0.84f + 0.04f * MathF.Sin(y * 0.01f) + pores * 0.2f;
                var g = 0.64f + pores * 0.2f;
                var b = 0.54f + pores * 0.2f;
                afterD[0][i] = r;
                afterD[1][i] = g;
                afterD[2][i] = b;
                heightAfter[i] = pores;
                var spot = 0f;
                foreach (var s in spots)
                {
                    var d2 = (x - s.X) * (x - s.X) + (y - s.Y) * (y - s.Y);
                    if (d2 < 9 * s.R * s.R)
                        spot = Math.Max(spot, MathF.Exp(-d2 / (2f * s.R * s.R)));
                }
                beforeD[0][i] = r * (1 - 0.35f * spot);
                beforeD[1][i] = g * (1 - 0.45f * spot);
                beforeD[2][i] = b * (1 - 0.45f * spot);
                heightBefore[i] = pores + 0.6f * spot;
            }
        }
        return (beforeD, afterD,
            NormalSlopes.Encode(NormalSlopes.FromHeight(heightBefore, size, size, 4f)),
            NormalSlopes.Encode(NormalSlopes.FromHeight(heightAfter, size, size, 4f)));
    }

    /// <summary>A stand-in seam strip sheet: two bands, the lower one a shade off before and matched after.</summary>
    private static PlanarImage Strip()
    {
        const int w = 1024, h = 1300;
        var image = new PlanarImage(w, h, 3);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var band = y % 130;
                var lower = band >= 64;
                var before = y < 130;
                var shade = lower && before ? 0.85f : 1f;
                image[0][i] = band is 0 or 129 ? 0.12f : 0.8f * shade;
                image[1][i] = band is 0 or 129 ? 0.12f : 0.6f * shade;
                image[2][i] = band is 0 or 129 ? 0.12f : 0.5f * shade;
            }
        }
        return image;
    }
}
