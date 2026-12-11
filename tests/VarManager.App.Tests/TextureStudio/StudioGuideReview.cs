using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.Sections;
using VarManager.App.TextureStudio;
using VarManager.Core.Settings;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T9-8: the detail pane on each Texture Studio tab (the guide; on Cleanup, the guide
/// over the list of changes, before and after Find spots, and with the guide folded), rendered offscreen
/// with RenderTargetBitmap from the real XAML (dark theme) in a message-only HwndSource (never shown),
/// over the synthetic studio library. Writes PNGs to out/review/T9-8/ only when VM_REVIEW is set.
/// </summary>
public class StudioGuideReview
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

    private static void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (Application.Current is null)
            _ = new Application();
#pragma warning disable WPF0001
        Application.Current!.ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(TextureStudioView).Assembly.GetName().Name};component/Themes/Shell.xaml") });

        var outDir = Path.Combine(RepoRoot(), "out", "review", "T9-8");
        Directory.CreateDirectory(outDir);

        var fake = new CleanupReviewTests.FakeClean();
        using var fixture = new StudioFixture(registry: new JobRegistry().Register(fake));
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        var studio = fixture.Studio;
        studio.DetailPane = new DetailPaneState(new UiState());

        // The pane as the window has it: the detail pane's width and background, content picked by its template.
        var pane = new ContentControl { Focusable = false };
        pane.Resources.Add(new DataTemplateKey(typeof(StudioDetailViewModel)), new DataTemplate(typeof(StudioDetailViewModel)) { VisualTree = new FrameworkElementFactory(typeof(StudioDetailView)) });
        pane.Resources.Add(new DataTemplateKey(typeof(CleanupDetailsViewModel)), new DataTemplate(typeof(CleanupDetailsViewModel)) { VisualTree = new FrameworkElementFactory(typeof(CleanupDetailsView)) });
        var host = new Border { Child = pane, BorderThickness = new Thickness(1, 1, 0, 0) };
        host.SetResourceReference(Border.BackgroundProperty, "LayerFillColorDefaultBrush");
        host.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        host.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        host.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");
        const int width = 340, height = 1000;
        using var source = new HwndSource(new HwndSourceParameters("T9-8 review") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = width, Height = height })
        {
            RootVisual = host,
        };

        foreach (var t in studio.Tabs.Where(t => t != studio.Cleanup))
        {
            studio.SelectedTab = t;
            pane.Content = studio.Detail;
            Snap(host, width, height, Path.Combine(outDir, $"guide_{t.Key}.png"));
        }

        studio.SelectedTab = studio.Cleanup;
        pane.Content = studio.Detail;
        Snap(host, width, height, Path.Combine(outDir, "guide_cleanup_before_find.png"));
        Pump(tab.RunAsync());
        Snap(host, width, height, Path.Combine(outDir, "guide_cleanup_spots_listed.png"));
        studio.DetailPane.IsStudioGuideExpanded = false;
        Snap(host, width, height, Path.Combine(outDir, "guide_cleanup_folded.png"));
        studio.SelectedTab = studio.Convert;
        pane.Content = studio.Detail;
        Snap(host, width, height, Path.Combine(outDir, "guide_convert_folded.png"));
    }

    private static void Snap(FrameworkElement root, double width, double height, string path)
    {
        for (var pass = 0; pass < 4; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            // The theme's expander animates its content in: let it finish.
            Pump(Task.Delay(pass == 0 ? 800 : 0));
        }
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void Pump(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        var drain = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => drain.Continue = false);
        Dispatcher.PushFrame(drain);
        if (task.IsFaulted)
            throw task.Exception!;
    }
}
