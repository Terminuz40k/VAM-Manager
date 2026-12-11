using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.TextureStudio;
using VarManager.Core.Shared;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// Review output for T13-3: the Skin Builder's slot grid empty, filled from a converted set, with a UV set
/// mismatch, with mixed maps and a missing file, its slot menu, and the whole tab at a narrow width; rendered
/// offscreen from the real XAML over synthetic maps. A dropped tray map is raised as a real drop event.
/// Writes PNGs to out/review/T13-3/ only when VM_REVIEW is set.
/// </summary>
public class SkinGridReview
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
        var outDir = Path.Combine(RepoRoot(), "out", "review", "T13-3");
        Directory.CreateDirectory(outDir);

        IReadOnlyList<CharacterUvSet> characters = [.. new[] { "Female 1", "Female 2", "Female 4", "Female 5", "Female 6", "Female 7", "Kayla", "Lexi" }
            .Select(n => new CharacterUvSet { Character = n, UvSet = "UV: Base Female", Gender = "female" }),
            new CharacterUvSet { Character = "Female 3", UvSet = "UV: Olympia", Gender = "female" }];
        using var fixture = new StudioFixture(pickFile: (_, _) => null, characters: () => characters);
        var studio = fixture.Studio;
        var background = (Brush?)Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") ?? Brushes.Black;
        var tab = studio.SkinBuilder;
        studio.SelectedPage = tab;

        var view = new TextureStudioView { DataContext = studio, Width = 1000, Height = 760 };
        var screen = new Border { Background = background, Child = view };
        Snap(screen, Path.Combine(outDir, "1_empty.png"));

        // A converted set with a genitals tile, made-up maps.
        var set = Directory.CreateDirectory(fixture.Combine("vmtex", "hana")).FullName;
        var seed = 1;
        foreach (var zone in new[] { "face", "torso", "limbs", "genitals" })
        {
            File.WriteAllBytes(Path.Combine(set, $"hana_{zone}_D_00000{seed}.png"), StudioFixture.Skin(256, 0.86f, 0.66f - seed * 0.03f, 0.55f - seed * 0.04f, seed));
            File.WriteAllBytes(Path.Combine(set, $"hana_{zone}_S_00000{seed}.png"), StudioFixture.Grey(256, 0.3f + seed * 0.05f));
            File.WriteAllBytes(Path.Combine(set, $"hana_{zone}_N_00000{seed}.png"), StudioFixture.FlatNormal(256));
            seed++;
        }
        File.WriteAllBytes(Path.Combine(set, "hana_FACE_MU1_face_D_0000a1.png"), StudioFixture.Skin(256, 0.9f, 0.5f, 0.6f, 9));
        File.WriteAllText(Path.Combine(set, "job_0000a2.json"), """{ "type": "convert", "parameters": { "name": "hana" } }""");
        tab.AddFolder(set);
        Snap(screen, Path.Combine(outDir, "2_filled.png"));
        Assert.Equal("12 of 24 slots filled", tab.Grid.SummaryText);

        // The slot's own menu, its items laid out as the popup shows them.
        var face = tab.Grid.Slots.First();
        var menu = SkinGridView.MenuFor(face);
        Assert.Equal(6, menu.Items.Count); // heading, two maps, separator, pick, empty

        // A character of another UV set: the mismatch with the fitting ones offered.
        tab.Grid.UseCharacterCommand.Execute("Female 3");
        view.Height = 1500;
        Snap(screen, Path.Combine(outDir, "3_uv_mismatch.png"));

        // A map of another look dropped on a slot through the real drop event, and one file gone.
        tab.Grid.UseCharacterCommand.Execute("Lexi");
        var picker = Descendants(view).OfType<ComboBox>().First(b => b.DataContext is SkinGridViewModel);
        Assert.Equal("Lexi", picker.SelectionBoxItem?.ToString()); // the box shows it, also after the list changed
        var other = Directory.CreateDirectory(fixture.Combine("other")).FullName;
        var limbs = Path.Combine(other, "limbs_D_clean.png");
        File.WriteAllBytes(limbs, StudioFixture.Skin(256, 0.5f, 0.35f, 0.28f, 12));
        tab.Send(new SkinTrayGathered(SkinTrayTools.Cleanup, "Other look", other, false, [new SkinTrayItem { Path = limbs, Kind = "limbs-diffuse" }]), character: "Female 3");
        Snap(screen, Path.Combine(outDir, "4_before_drop.png"));
        var target = Descendants(view).OfType<Button>().Single(b => b.DataContext is SkinSlotViewModel { Region: SkinRegion.Limbs, Map: SkinMap.Diffuse });
        var dragged = Descendants(view).OfType<Border>().First(b => SkinTrayDrag.GetItem(b) is { Path: var p } && p == limbs);
        var drop = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), BindingFlags.NonPublic | BindingFlags.Instance, null,
            [new DataObject(SkinTrayDrag.Format, SkinTrayDrag.GetItem(dragged)!), DragDropKeyStates.None, DragDropEffects.Copy, target, new Point()], null)!;
        drop.RoutedEvent = DragDrop.DropEvent;
        target.RaiseEvent(drop);
        Assert.True(drop.Handled);
        File.Delete(Path.Combine(set, "hana_torso_S_000002.png"));
        tab.Grid.Slots.Single(s => s is { Region: SkinRegion.Genitals, Map: SkinMap.Diffuse }).ClearCommand.Execute(null);
        tab.Refresh();
        Snap(screen, Path.Combine(outDir, "5_mixed_missing_blend.png"));

        // As narrow as the screen gets beside the sidebar and the detail pane.
        view.Width = 640;
        Snap(screen, Path.Combine(outDir, "6_narrow.png"));
    }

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
