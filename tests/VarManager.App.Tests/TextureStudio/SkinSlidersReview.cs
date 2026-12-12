using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Core.Shared;
using VarManager.Core.SkinPresets;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T13-4: the Skin Builder's sliders with VaM's default profile, with Kayla (a value outside its
/// slider's span), a color picker open, changed sliders beside a set with a profile attached, and all of it at a
/// narrow width; rendered offscreen from the real XAML. Real slider, double-click and color square input is raised
/// on the way. Writes PNGs to out/review/T13-4/ only when VM_REVIEW is set.
/// </summary>
public class SkinSlidersReview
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
        var outDir = Path.Combine(RepoRoot(), "out", "review", "T13-4");
        Directory.CreateDirectory(outDir);

        IReadOnlyList<CharacterUvSet> characters = [.. new[] { "Female 1", "Kayla", "Lexi" }.Select(n => new CharacterUvSet { Character = n, UvSet = "UV: Base Female", Gender = "female" })];
        using var fixture = new StudioFixture(pickFile: (_, _) => null, characters: () => characters);
        var studio = fixture.Studio;
        var background = (Brush?)Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") ?? Brushes.Black;
        var tab = studio.SkinBuilder;
        studio.SelectedPage = tab;
        var sliders = tab.Grid.Sliders;
        var view = new SkinSlidersView { DataContext = sliders, Width = 1000 };
        var screen = new Border { Background = background, Padding = new Thickness(12), Child = view };
        Snap(screen, Path.Combine(outDir, "1_empty_grid.png"));

        var set = Directory.CreateDirectory(fixture.Combine("vmtex", "demo")).FullName;
        File.WriteAllBytes(Path.Combine(set, "demo_torso_D_0000b1.png"), StudioFixture.Skin(64, 0.86f, 0.66f, 0.55f, 1));
        File.WriteAllText(Path.Combine(set, "job_0000a2.json"), """{ "type": "convert", "parameters": { "name": "demo" } }""");
        tab.AddFolder(set);
        Snap(screen, Path.Combine(outDir, "2_default.png"));

        sliders.SelectedProfile = sliders.Profiles.Single(p => p.Id == "kayla");
        sliders.AttachCommand.Execute(null);
        Snap(screen, Path.Combine(outDir, "3_kayla_attached.png"));
        var bumpiness = Sliders(view).Single(s => s.DataContext is SkinNumberViewModel { Field: SkinPreset.SpecularBumpiness });
        Assert.Equal(1.464, bumpiness.Maximum, 3);
        Assert.Equal(1.464, bumpiness.Value, 3);
        Assert.False(sliders.IsChanged); // showing a value never changes it

        // A real slider move, and a double-click that resets it.
        bumpiness.Value = 1.2;
        Assert.Equal(1.2f, tab.Grid.Model.Sliders.Number(SkinPreset.SpecularBumpiness));
        Assert.Equal(1.464, bumpiness.Maximum, 3); // the end doesn't follow the thumb inwards
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
        typeof(MouseButtonEventArgs).GetField("_count", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(click, 2);
        bumpiness.RaiseEvent(click);
        Assert.False(sliders.IsChanged);

        // The picker: the square's own properties, as a drag sets them.
        sliders.Colors[2].IsOpen = true;
        Snap(screen, Path.Combine(outDir, "4_color_picker.png"));
        var square = Descendants(view).OfType<SkinColorSquare>().Single();
        square.SetCurrentValue(SkinColorSquare.SaturationProperty, 0.5);
        Assert.Equal(0.5f, tab.Grid.Model.Sliders.Color(SkinPreset.SubsurfaceColor).S);
        Assert.Equal(0.06976748f, tab.Grid.Model.Sliders.Color(SkinPreset.SubsurfaceColor).H);

        sliders.Numbers[1].Text = "9,5";
        sliders.SaveAsCommand.Execute(null);
        Snap(screen, Path.Combine(outDir, "5_changed_naming.png"));
        sliders.CancelNameCommand.Execute(null);

        tab.Groups[0].FillGridCommand.Execute(null); // the set's profile is offered, the changes are kept
        tab.Grid.UseCharacterCommand.Execute("Female 1");
        view.Width = 640;
        Snap(screen, Path.Combine(outDir, "6_narrow_kept.png"));

        var page = new TextureStudioView { DataContext = studio, Width = 1000, Height = 2100 };
        Snap(new Border { Background = background, Child = page }, Path.Combine(outDir, "7_whole_tab.png"));
    }

    private static IEnumerable<Slider> Sliders(DependencyObject root) => Descendants(root).OfType<Slider>();

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var below in Descendants(child))
                yield return below;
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
