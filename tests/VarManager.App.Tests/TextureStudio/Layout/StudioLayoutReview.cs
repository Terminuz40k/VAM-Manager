using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.TextureSets;

namespace VarManager.App.Tests.TextureStudio.Layout;

/// <summary>
/// Review output for U3-1: the new Texture Studio parts put together (<see cref="StudioStage"/>), with the real dark
/// theme, rendered offscreen (never shown) at several window sizes. Writes PNGs to out/review/U3-1/ (or the folder in
/// VM_REVIEW_OUT) only when VM_REVIEW is set.
/// </summary>
[Collection(LargeImages.Name)]
public class StudioLayoutReview
{
    private sealed class ReviewFactAttribute : FactAttribute
    {
        public ReviewFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
                Skip = "Review output: set VM_REVIEW=1 to write it.";
        }
    }

    /// <summary>The inside of a window in device independent pixels, and the scaling it is rendered at.</summary>
    private sealed record WindowSize(string Name, double Width, double Height, double Scale = 1, bool Details = false);

    private static readonly WindowSize Wide = new("1600x1000", 1600, 1000);

    // A 1600 x 1000 window at 150%: the app gets 1067 x 667.
    private static readonly WindowSize[] Sizes = [Wide, new("1100x800", 1100, 800), new("150pct", 1600 / 1.5, 1000 / 1.5, 1.5)];

    private static readonly WindowSize Stacked = new("1100x800_details", 1100, 800, 1, true);

    private static readonly WindowSize[] More = [new("1600x1000_details", 1600, 1000, 1, true), new("1280x800_details", 1280, 800, 1, true), Stacked, new("900x560_smallest", 900, 560), new("1100x560_details", 1100, 560, 1, true), new("900x560_details", 900, 560, 1, true)];

    [ReviewFact]
    public void Write_review_renders() => StudioStage.OnSta(() =>
    {
        if (Application.Current is null)
            _ = new Application();
#pragma warning disable WPF0001
        Application.Current!.ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(StudioFrame).Assembly.GetName().Name};component/Themes/Shell.xaml") });

        var folder = Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } given ? given : Path.Combine(RepoRoot(), "out", "review", "U3-1");
        Directory.CreateDirectory(folder);

        Render("swap_ready", [.. Sizes, .. More], s =>
        {
            s.SwapReady();
            return s.SwapFrame();
        });
        Render("swap_running", Sizes, s =>
        {
            s.SwapReady();
            s.SwapBar.ShowRunning("Matching the skin tone, part 2 of 3", 0.45);
            return s.SwapFrame();
        });
        Render("swap_done", [.. Sizes, Stacked], s =>
        {
            s.SwapDone();
            return s.SwapFrame();
        });
        Render("swap_done_maps", Sizes, s =>
        {
            s.SwapDone();
            s.SwapPicture.ShowView(StudioPreviewPicture.ResultsView);
            s.Results.IsOtherOpen = true;
            return s.SwapFrame();
        });
        Render("swap_cant_run", Sizes, s =>
        {
            s.SwapReady();
            s.SwapParts[TextureSlots.Genitals].Block("not in this body");
            s.SwapBar.ShowBlocked(["The body has no limbs picture. Choose another body, or add the file under Map files.", "The face and the body have different sizes."], "Can't swap the body yet");
            return s.SwapFrame();
        });
        Render("swap_nothing_picked", Sizes, s =>
        {
            foreach (var part in s.SwapParts.Parts)
                part.Block("no look yet");
            s.SwapBar.ShowBlocked(["Choose the look whose face you keep, and the body to use."]);
            return s.SwapFrame();
        });
        Render("swap_failed", [Wide], s =>
        {
            s.SwapReady();
            s.SwapBar.ShowFailed("A picture of the body can't be read. Nothing was kept, and your files are unchanged.");
            return s.SwapFrame();
        });
        Render("swap_open_sections", [Wide], s =>
        {
            s.SwapReady();
            var frame = s.SwapFrame();
            foreach (var fold in ((StackPanel)frame.Sections!).Children.OfType<StudioFold>())
            {
                fold.IsExpanded = true;
                fold.Content = new TextBlock { Text = "What is inside." };
            }
            return frame;
        });
        Render("picker", [.. Sizes, Stacked], s =>
        {
            s.SwapReady();
            s.FaceCard.IsPicking = true;
            return s.SwapFrame();
        });
        Render("picker_searched", [Wide], s =>
        {
            s.SwapReady();
            s.BodyCard.IsPicking = true;
            s.BodyCard.Picker!.Search = "body";
            return s.SwapFrame();
        });
        Render("picker_no_match", [Wide], s =>
        {
            s.SwapReady();
            s.FaceCard.IsPicking = true;
            s.FaceCard.Picker!.Search = "zzz";
            return s.SwapFrame();
        });
        Render("cleanup_found", [.. Sizes, .. More], s => s.CleanupFrame(true), 1);
        Render("cleanup_empty", Sizes, s => s.CleanupFrame(false), 1);
        Render("cleanup_done", [.. Sizes, .. More], s => s.CleanupFrame(true, after: true), 1);
        Render("convert", [Wide, new("1100x800", 1100, 800), Stacked], s => s.ConvertFrame(), 3);
        Render("light_it", [Wide, Stacked], s =>
        {
            s.SwapDone();
            s.SwapPicture.ShowView(PreviewModes.Relit);
            return s.SwapFrame();
        });
        Render("part_missing", [Wide], s =>
        {
            s.SwapReady();
            var all = StudioStage.Sources(false);
            s.Preview.Update(all with { Tiles = [.. all.Tiles.Where(t => t.Zone != TextureSlots.Torso)] });
            return s.SwapFrame();
        });
        Render("folder_failed", [Wide], s =>
        {
            s.SwapReady();
            s.FaceCard.IsPicking = true;
            s.FaceCard.Problem = @"No skin maps found by name in X:\Empty folder, so nothing changed.";
            return s.SwapFrame();
        });

        foreach (var state in new[] { "default", "hover", "pressed", "focus", "disabled" })
        {
            using var stage = new StudioStage();
            stage.SwapReady();
            var frame = stage.SwapFrame();
            frame.IsEnabled = state != "disabled";
            Save(stage, StudioStage.Window(frame, 0, withShell: false), Wide, Path.Combine(folder, $"states_{state}.png"), root => Force(root, state));
        }

        void Render(string name, IEnumerable<WindowSize> sizes, Func<StudioStage, StudioFrame> build, int tab = 0)
        {
            foreach (var size in sizes)
            {
                using var stage = new StudioStage();
                var root = StudioStage.Window(build(stage), tab, withShell: false, size.Details);
                Save(stage, root, size, Path.Combine(folder, $"{name}_{size.Name}.png"));
            }
        }
    });

    private static void Save(StudioStage stage, FrameworkElement root, WindowSize size, string path, Action<FrameworkElement>? before = null)
    {
        // A message-only window: never on screen.
        using var source = new HwndSource(new HwndSourceParameters("U3-1 review") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = (int)size.Width, Height = (int)size.Height })
        {
            RootVisual = root,
        };
        stage.Layout(root, size.Width, size.Height);
        // The results' thumbnails are read from disk on other threads.
        for (var i = 0; i < 60; i++)
        {
            StudioStage.Pump(Task.Delay(15));
            if (StudioStage.Find<FrameworkElement>(root).Select(e => e.DataContext).OfType<StudioResultItem>().All(r => r.Thumbnail?.IsLoaded != false))
                break;
        }
        before?.Invoke(root);
        stage.Layout(root, size.Width, size.Height);
        var bitmap = new RenderTargetBitmap((int)Math.Round(size.Width * size.Scale), (int)Math.Round(size.Height * size.Scale), 96 * size.Scale, 96 * size.Scale, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>Puts every control in a state only the mouse or the keyboard gives it, so one picture shows them all.</summary>
    private static void Force(FrameworkElement root, string state)
    {
        var controls = StudioStage.Find<Control>(root).Where(c => c is ButtonBase or ListBoxItem or Slider or Thumb or TabItem).ToList();
        foreach (var control in controls)
        {
            if (state is "hover" or "pressed")
                Set(typeof(UIElement), "IsMouseOverPropertyKey", control);
            if (state == "pressed" && control is ButtonBase)
                Set(typeof(ButtonBase), "IsPressedPropertyKey", control);
            if (state == "focus" && control is { Focusable: true, IsVisible: true, FocusVisualStyle: { } ring } && AdornerLayer.GetAdornerLayer(root) is null)
                Ring(root, control, ring);
        }

        static void Set(Type owner, string key, DependencyObject control) =>
            control.SetValue((DependencyPropertyKey)owner.GetField(key, BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!, true);
    }

    /// <summary>The focus ring as the app draws it, over the control.</summary>
    private static void Ring(FrameworkElement root, Control control, Style style)
    {
        var at = control.TransformToAncestor(root).TransformBounds(new Rect(control.RenderSize));
        var ring = new Control { Style = style, Width = at.Width, Height = at.Height, Margin = new Thickness(at.X, at.Y, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumnSpan(ring, 3);
        Grid.SetRowSpan(ring, 2);
        ((Grid)root).Children.Add(ring);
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
}
