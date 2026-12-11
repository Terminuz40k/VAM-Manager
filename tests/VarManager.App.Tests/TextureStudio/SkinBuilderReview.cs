using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T13-2: the Skin Builder tab (empty, then with a Convert send, a set job and a merge
/// added from their folders, one file gone) and the Convert tab's Send to Skin Builder button after a run,
/// rendered offscreen with RenderTargetBitmap from the real XAML over synthetic data. Writes PNGs to
/// out/review/T13-2/ only when VM_REVIEW is set.
/// </summary>
public class SkinBuilderReview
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
    public void Write_review_renders()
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

    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (Application.Current is null)
            _ = new Application();
#pragma warning disable WPF0001
        Application.Current!.ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(TextureStudioView).Assembly.GetName().Name};component/Themes/Shell.xaml") });
        var outDir = Path.Combine(RepoRoot(), "out", "review", "T13-2");
        Directory.CreateDirectory(outDir);

        var fake = new SkinBuilderTrayTests.FakeMaps("convert", "V4 Skin_face_D", "V4 Skin_face_N", "V4 Skin_torso_D", "V4 Skin_torso_N", "V4 Skin_limbs_D", "V4 Skin_review");
        using var fixture = new StudioFixture(registry: new JobRegistry().Register(fake), pickFolder: _ => null);
        var studio = fixture.Studio;
        var background = (Brush?)Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") ?? Brushes.Black;

        // The whole screen on the Skin Builder, tray empty.
        var view = new TextureStudioView { DataContext = studio, Width = 1280, Height = 760 };
        var screen = new Border { Background = background, Child = view };
        studio.SelectedPage = studio.SkinBuilder;
        Snap(screen, Path.Combine(outDir, "skin_builder_empty.png"));

        // Convert: run, then the Send button and its line.
        var convert = (ConvertTabViewModel)TextureStudioJobTests.Arrange(fixture, "convert", "v4");
        Wait(convert.RunAsync());
        convert.SendToSkinBuilder();
        var body = new ContentControl { Content = convert, ContentTemplate = (DataTemplate)view.Resources["TabBodyTemplate"], Width = 980 };
        body.Resources.MergedDictionaries.Add(view.Resources);
        Snap(new Border { Background = background, Padding = new Thickness(12), Child = body }, Path.Combine(outDir, "convert_send_button.png"));

        // A set job and a merge, added from their folders; one file of the set gone since.
        var set = SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "set"));
        Recolour(set);
        studio.SkinBuilder.AddFolder(set);
        var merge = Directory.CreateDirectory(fixture.Combine("vmtex", "merge")).FullName;
        File.WriteAllBytes(Path.Combine(merge, "lips_and_mu_face_detail_0000f1.png"), SkinBuilderTrayTests.Png(0.75f, 0.25f, 0.35f));
        File.WriteAllText(Path.Combine(merge, "lips_and_mu_merge_0000f3.json"), """{ "kind": "faceDetail", "output": "lips_and_mu_face_detail_0000f1.png" }""");
        File.WriteAllText(Path.Combine(merge, "job_0000f4.json"), """{ "type": "merge-layers", "parameters": { "name": "lips_and_mu" } }""");
        studio.SkinBuilder.AddFolder(merge);
        File.Delete(Directory.GetFiles(set, "skin_LIPS_Red_face_D_*.png").Single());
        studio.SelectedPage = studio.Convert;
        studio.SelectedPage = studio.SkinBuilder;
        view.Height = 1500;
        Snap(screen, Path.Combine(outDir, "skin_builder_tray.png"));

        var tray = new ContentControl { Content = studio.SkinBuilder, Width = 980 };
        tray.Resources.MergedDictionaries.Add(view.Resources);
        Snap(new Border { Background = background, Padding = new Thickness(12), Child = tray }, Path.Combine(outDir, "tray_close.png"));
    }

    /// <summary>Gives the set folder's maps colours of their own, so the thumbnails are told apart.</summary>
    private static void Recolour(string folder)
    {
        var shade = 0.2f;
        foreach (var file in Directory.GetFiles(folder, "*.png").Order(StringComparer.Ordinal))
        {
            shade += 0.06f;
            File.WriteAllBytes(file, SkinBuilderTrayTests.Png(0.95f - shade / 2, 0.45f + shade / 3, 0.3f + shade / 2));
        }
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
