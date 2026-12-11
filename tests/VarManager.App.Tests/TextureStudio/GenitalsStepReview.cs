using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tests;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T11-8d: the genitals step card on Body swap (donor picker with thumbnails, a refused
/// donor, an added one; before a run, after a run with the tile built, after another donor is picked)
/// and on Cleanup's face tile, rendered offscreen from the real XAML over the synthetic library and the
/// procedural genitals layout. Writes PNGs to out/review/T11-8d/ only when VM_REVIEW is set.
/// </summary>
public class GenitalsStepReview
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)));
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

    /// <summary>Waits for a task while the dispatcher keeps running (its continuations come back here).</summary>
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
        Application.Current!.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(TextureStudioView).Assembly.GetName().Name};component/Themes/Shell.xaml") });
        var studioView = new TextureStudioView();
        var outDir = Path.Combine(RepoRoot(), "out", "review", "T11-8d");
        Directory.CreateDirectory(outDir);

        var registry = new JobRegistry().Register(new GenitalsStepTests.FakeBodySwap()).Register(new GenitalsTileJob());
        using var fixture = new StudioFixture(registry: registry, genitals: true, defaultDonor: GenitalDonorKeys.FemaleBase,
            // As in the app, a file dialog is there (here it picks nothing), so Add donor file… shows enabled.
            pickFile: (_, _) => null);
        var tab = (BodySwapTabViewModel)TextureStudioJobTests.Arrange(fixture, "body-swap", "both");
        var step = tab.Genitals!;
        Wait(step.List.Pending);
        // An added donor of its own (darker), next to FemaleBase and the look's own 256 px map (refused).
        var donor = GenitalLayout.Genitals();
        foreach (var plane in donor.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] *= 0.8f;
        }
        var donorPath = Path.Combine(Directory.CreateDirectory(fixture.Combine("donors", "Darker")).FullName, "genitalsD.png");
        ImageIO.SavePng(donor, donorPath);
        Wait(step.List.AddDonor(donorPath));

        var card = new ContentControl { Content = step, Width = 820 };
        card.Resources.MergedDictionaries.Add(studioView.Resources);
        var root = new Border { Background = (Brush?)Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") ?? Brushes.Black, Padding = new Thickness(12), Child = card };
        Snap(root, Path.Combine(outDir, "card_before_run.png"));

        Wait(tab.RunAsync());
        Snap(root, Path.Combine(outDir, "card_after_run.png"));

        step.Selected = step.Items.Single(i => i.Origin == "Added by you");
        Snap(root, Path.Combine(outDir, "card_other_donor.png"));

        // The whole tab body: the card sits between the job and Run, Run's status names the genitals tile.
        var body = new ContentControl { Content = tab, ContentTemplate = (DataTemplate)studioView.Resources["TabBodyTemplate"], Width = 860 };
        body.Resources.MergedDictionaries.Add(studioView.Resources);
        Wait(tab.BuildGenitalsNowAsync());
        Snap(new Border { Background = root.Background, Padding = new Thickness(12), Child = body }, Path.Combine(outDir, "body_swap_tab.png"));

        var cleanup = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        var cleanupCard = new ContentControl { Content = cleanup.Genitals, Width = 820 };
        cleanupCard.Resources.MergedDictionaries.Add(studioView.Resources);
        Snap(new Border { Background = root.Background, Padding = new Thickness(12), Child = cleanupCard }, Path.Combine(outDir, "cleanup_face.png"));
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
