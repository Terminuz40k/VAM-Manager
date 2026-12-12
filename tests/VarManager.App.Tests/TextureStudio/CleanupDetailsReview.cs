using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T7-7: the Cleanup tab (sensitivity, Reset) and its details pane, rendered offscreen
/// with RenderTargetBitmap from the real XAML (dark theme) in a message-only HwndSource (never shown),
/// over the synthetic studio library and a stand-in clean job's fixed spot list. Writes PNGs to
/// out/review/T7-7/ only when VM_REVIEW is set.
/// </summary>
public class CleanupDetailsReview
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

        var outDir = Path.Combine(RepoRoot(), "out", "review", "T7-7");
        Directory.CreateDirectory(outDir);

        var fake = new CleanupReviewTests.FakeClean();
        using var fixture = new StudioFixture(registry: new JobRegistry().Register(fake));
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        var studio = fixture.Studio;

        var details = new CleanupDetailsView { DataContext = tab.Details, Width = 340 };
        var view = new TextureStudioView { DataContext = studio };
        var panel = new DockPanel();
        DockPanel.SetDock(details, Dock.Right);
        panel.Children.Add(details);
        panel.Children.Add(view);
        var host = new Border { Child = panel, Padding = new Thickness(16) };
        host.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        host.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        host.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");
        const int width = 1700, height = 1600;
        using var source = new HwndSource(new HwndSourceParameters("T7-7 review") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = width, Height = height })
        {
            RootVisual = host,
        };

        Snap(host, width, height, Path.Combine(outDir, "tab_before_find.png"));

        Pump(tab.RunAsync());
        Snap(host, width, height, Path.Combine(outDir, "tab_spots_listed.png"));

        // One spot switched off and one hidden, as the user would in the details pane.
        var spots = tab.Candidates.ToList();
        spots[0].IsEnabled = false;
        spots[1].IsShown = false;
        Snap(host, width, height, Path.Combine(outDir, "tab_spot_off_hidden.png"));

        tab.ResetCommand.Execute(null);
        Snap(host, width, height, Path.Combine(outDir, "tab_after_reset.png"));

        // Another sensitivity: the list found at the default no longer applies, so Find spots again.
        tab.UndoResetCommand.Execute(null);
        tab.Sensitivity = 0.6;
        Snap(host, width, height, Path.Combine(outDir, "tab_other_sensitivity.png"));

        // T7-8: the Genitals part found and painted, its layout files missing, and a look without the map.
        var genitalsDir = Directory.CreateDirectory(Path.Combine(RepoRoot(), "out", "review", "T7-8")).FullName;
        tab.SelectTile("genitals");
        Snap(host, width, height, Path.Combine(genitalsDir, "tab_genitals_files_missing.png"));
        foreach (var (hasMap, name) in new[] { (true, "tab_genitals.png"), (false, "tab_look_without_genitals_map.png") })
        {
            using var other = new StudioFixture(registry: new JobRegistry().Register(new CleanupReviewTests.FakeClean()), genitals: true, lookGenitals: hasMap);
            var otherTab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(other, "cleanup", hasMap ? "genitals" : "torso");
            Pump(otherTab.RunAsync());
            details.DataContext = otherTab.Details;
            view.DataContext = other.Studio;
            Snap(host, width, height, Path.Combine(genitalsDir, name));
        }
    }

    private static void Snap(FrameworkElement root, double width, double height, string path)
    {
        for (var pass = 0; pass < 4; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            Pump(Task.CompletedTask);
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
