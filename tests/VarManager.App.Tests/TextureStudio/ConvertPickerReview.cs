using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Textures.Converter;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T11-10: the Convert tab's Sources with a picker row, rendered offscreen from the
/// real XAML template over the synthetic library (no skins). Writes PNGs to out/review/T11-10/ only
/// when VM_REVIEW is set.
/// </summary>
public class ConvertPickerReview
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
        var outDir = Path.Combine(RepoRoot(), "out", "review", "T11-10");
        Directory.CreateDirectory(outDir);

        using var fixture = new StudioFixture();
        var folder = SyntheticDaz.WriteSkin(fixture.Combine("skins", "Review Skin"));
        File.Move(Path.Combine(folder, "skin_FACE.png"), Path.Combine(folder, "skin_FACE_Pale.png"));
        File.WriteAllBytes(Path.Combine(folder, "skin_FACE_Tan.png"), StudioFixture.Skin(64, 0.6f, 0.4f, 0.3f, 9));
        var view = fixture.Studio.Convert;
        fixture.Studio.SelectedTab = view;
        view.SelectRoute("v4");
        view.SourceFolder = folder;

        var host = new ContentControl { Content = view, ContentTemplate = (DataTemplate)studioView.Resources["TabBodyTemplate"], Width = 820 };
        host.Resources.MergedDictionaries.Add(studioView.Resources);
        var root = new Border { Background = (Brush?)Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") ?? Brushes.Black, Padding = new Thickness(12), Child = host };

        Snap(root, Path.Combine(outDir, "sources_unchosen.png"));
        var picker = view.Sources.Single(s => s.Picker is not null).Picker!;
        picker.Selected = picker.Items.Single(i => i.Value == ConvertVariants.All);
        Snap(root, Path.Combine(outDir, "sources_convert_all.png"));
        picker = view.Sources.Single(s => s.Picker is not null).Picker!;
        picker.Selected = picker.Items[1];
        Snap(root, Path.Combine(outDir, "sources_picked.png"));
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
