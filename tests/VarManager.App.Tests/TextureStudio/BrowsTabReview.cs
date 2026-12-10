using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T9-5: the Texture Studio screen on the Brows tab, rendered offscreen with
/// RenderTargetBitmap from the real XAML (dark theme) in a message-only HwndSource (never shown), over
/// the synthetic studio library. With the samples' G2F files, Find and Remove and regrow run with the
/// real handlers on a procedural face with painted brows, so the result and the preview show real
/// outputs. Writes PNGs to out/review/T9-5/ only when VM_REVIEW is set.
/// </summary>
[Collection(LargeImages.Name)]
public class BrowsTabReview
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(10)));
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

        var outDir = Path.Combine(RepoRoot(), "out", "review", "T9-5");
        Directory.CreateDirectory(outDir);

        var g2f = Samples.G2fFolder;
        const int size = 512;
        using var fixture = g2f is null
            ? new StudioFixture(size: size)
            : new StudioFixture(g2f, size: size, faceDiffuse: s => TextureStudioRealFileTests.FaceWithBrows(g2f, s));
        var studio = fixture.Studio;
        studio.SelectedTab = studio.Brows;
        var brows = studio.Brows;

        var view = new TextureStudioView { DataContext = studio };
        var host = new Border { Child = view, Padding = new Thickness(16) };
        host.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        host.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        host.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");
        const int width = 1400, height = 2400;
        using var source = new HwndSource(new HwndSourceParameters("T9-5 review") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = width, Height = height })
        {
            RootVisual = host,
        };

        // No look picked: the steps, and the note on the hidden look.
        Snap(host, width, height, Path.Combine(outDir, "brows_no_look.png"), brows);

        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Hana");
        Pump(brows.Pending);
        Snap(host, width, height, Path.Combine(outDir, "brows_find_ready.png"), brows);
        if (g2f is null)
            return;

        Pump(brows.RunAsync());
        Pump(brows.ResultPending);
        Snap(host, width, height, Path.Combine(outDir, "brows_found_outline.png"), brows);

        brows.ShowHairFlow = true;
        Snap(host, width, height, Path.Combine(outDir, "brows_found_hair_flow.png"), brows);

        brows.SelectOperation(BrowsTabViewModel.Generate);
        Pump(brows.Pending);
        Pump(brows.RunAsync());
        Pump(brows.ResultPending);
        Snap(host, width, height, Path.Combine(outDir, "brows_regrown_compare.png"), brows);
    }

    private static void Snap(FrameworkElement root, double width, double height, string path, BrowsTabViewModel brows)
    {
        for (var pass = 0; pass < 4; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            Pump(brows.Preview.Pending);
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
