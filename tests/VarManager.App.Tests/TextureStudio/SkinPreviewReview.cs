using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Core.SkinPresets;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T13-5 test harness for the preview control: <see cref="SkinPreviewView"/> rendered offscreen with
/// RenderTargetBitmap from the real XAML (dark theme) in a message-only HwndSource (never shown), over the
/// samples' G2F figure and VaM's Lexi skin preset read in place (VM_VAM or VM_VAM_ROOT). Writes PNGs to
/// out/review/T13-5/ only when VM_REVIEW is set. The Skin Builder tab (T13-3, T13-4) hosts the same control.
/// </summary>
[Collection(LargeImages.Name)]
public class SkinPreviewControlReview
{
    private sealed class ReviewFactAttribute : FactAttribute
    {
        public ReviewFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
                Skip = "Review output: set VM_REVIEW=1 to write it.";
            else if (Samples.G2fFolder is null)
                Skip = "samples/Starter essentials/Genesis 2 not found (set VM_SAMPLES).";
        }
    }

    [ReviewFact]
    public void Write_control_renders()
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
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(SkinPreviewView).Assembly.GetName().Name};component/Themes/Shell.xaml") });
        var outDir = Directory.CreateDirectory(Path.Combine(RepoRoot(), "out", "review", "T13-5")).FullName;

        var g2f = Samples.G2fFolder!;
        var files = new G2fFiles(true, "samples",
            Path.Combine(g2f, "Genesis 2", "Female", "Genesis2Female.dsf"),
            Path.Combine(g2f, "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Base", "Base Female.dsf"));
        var vam = new[] { Environment.GetEnvironmentVariable("VM_VAM"), Environment.GetEnvironmentVariable("VM_VAM_ROOT") }
            .FirstOrDefault(p => p is { Length: > 0 } && Directory.Exists(p));
        var model = SkinPreviewViewModel.ForG2f(files, vam, null);

        var view = new SkinPreviewView { DataContext = model };
        var host = new Border { Child = view, Padding = new Thickness(16) };
        host.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        host.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        host.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");
        const int width = 560, height = 760;
        using var source = new HwndSource(new HwndSourceParameters("T13-5 review") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = width, Height = height })
        {
            RootVisual = host,
        };

        var lexi = vam is null ? null : Path.Combine(vam, "Custom", "Atom", "Person", "Skin", "Preset_REN_Lexi.vap");
        if (lexi is not null && File.Exists(lexi))
            Pump(model.LoadPresetAsync(SkinPreset.Load(lexi)));
        else
            Pump(model.SetSlotsAsync(new Dictionary<(SkinRegion, SkinMap), string>()));
        Snap(host, width, height, Path.Combine(outDir, "control_body.png"), model);

        model.ShowFaceCommand.Execute(null);
        Snap(host, width, height, Path.Combine(outDir, "control_face.png"), model);

        model.Orbit(-40, 5);
        model.Shading = model.Shading with { SpecularIntensity = 3, Gloss = 7 };
        Snap(host, width, height, Path.Combine(outDir, "control_face_turned_shiny.png"), model);
    }

    private static void Snap(FrameworkElement root, double width, double height, string path, SkinPreviewViewModel model)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            Pump(model.Idle);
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
