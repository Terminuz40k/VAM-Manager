using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Textures.Converter;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T11-13b: the Convert tab in whole-set mode with its review list of classes, rendered
/// offscreen from the real XAML templates over synthetic skins. Writes PNGs to out/review/T11-13b/ only
/// when VM_REVIEW is set.
/// </summary>
public class ConvertSetListReview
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(2)));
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
        var outDir = Path.Combine(RepoRoot(), "out", "review", "T11-13b");
        Directory.CreateDirectory(outDir);

        using var fixture = new StudioFixture();
        var folder = SyntheticDaz.WriteSkin(fixture.Combine("skins", "Review Skin"), 256);
        File.WriteAllBytes(Path.Combine(folder, "skin_FACE_MU.png"), StudioFixture.Skin(256, 0.75f, 0.4f, 0.45f, 11));
        File.WriteAllBytes(Path.Combine(folder, "skin_FACE_Bump.png"), StudioFixture.Skin(256, 0.5f, 0.5f, 0.5f, 13));
        File.WriteAllBytes(Path.Combine(folder, "skin_Teeth.png"), StudioFixture.Skin(256, 0.9f, 0.9f, 0.85f, 12));
        File.WriteAllText(Path.Combine(folder, "broken_TORSO_Spec.png"), "not an image");
        var view = fixture.Studio.Convert;
        fixture.Studio.SelectedTab = view;
        view.SelectRoute("v4");
        view.SelectMode(ConvertTabViewModel.WholeSetMode);
        view.SourceFolder = folder;

        var host = new ContentControl { Content = view, Width = 980 };
        host.Resources.MergedDictionaries.Add(studioView.Resources);
        var root = new Border { Background = (Brush?)Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") ?? Brushes.Black, Padding = new Thickness(12), Child = host };

        Snap(root, Path.Combine(outDir, "set_list_found.png"));
        view.SetList.Rows.Single(r => r.FileName == "skin_FACE_MU.png").Selected = new SetClass(SetKind.Lips, "face");
        Snap(root, Path.Combine(outDir, "set_list_changed.png"));

        // After a run: each row shows its file's result from the set report.
        view.Resolution = 2048;
        var run = view.RunAsync();
        var frame = new DispatcherFrame();
        run.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        run.GetAwaiter().GetResult();
        Snap(root, Path.Combine(outDir, "set_list_results.png"));

        // T11-10: two characters who share a body: the Characters row, and after the run the preview's line.
        var pair = SyntheticDaz.WriteSkin(fixture.Combine("skins", "Pair"), 256);
        File.Move(Path.Combine(pair, "skin_FACE.png"), Path.Combine(pair, "AnnHeadA.png"));
        File.WriteAllBytes(Path.Combine(pair, "BeaHeadA.png"), StudioFixture.Skin(256, 0.5f, 0.35f, 0.3f, 21));
        File.WriteAllBytes(Path.Combine(pair, "BeaMU01.png"), StudioFixture.Skin(256, 0.52f, 0.35f, 0.32f, 21));
        view.SourceFolder = pair;
        var pairFrame = new DispatcherFrame();
        var pairRun = view.RunAsync();
        pairRun.ContinueWith(_ => pairFrame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(pairFrame);
        pairRun.GetAwaiter().GetResult();
        Snap(root, Path.Combine(outDir, "set_list_characters.png"));

        // Map by map on the same folder: the line about what is left out.
        view.SelectMode(ConvertTabViewModel.MapByMapMode);
        view.SourceFolder = pair;
        Snap(root, Path.Combine(outDir, "map_by_map_left_out.png"));
    }

    private static void Snap(FrameworkElement root, string path)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(root.DesiredSize));
            root.UpdateLayout();
            var drain = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => drain.Continue = false);
            Dispatcher.PushFrame(drain);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
