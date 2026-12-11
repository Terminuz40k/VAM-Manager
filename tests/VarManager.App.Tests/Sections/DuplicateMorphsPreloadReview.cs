using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Morphs;
using VarManager.Core.Settings;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>
/// Review output for D18-3: Tools › Duplicate morphs, "Preload at startup", with the Turn off / Turn on preload
/// buttons per row and the bulk buttons for the selected rows, one package queued. Rendered offscreen with
/// RenderTargetBitmap from the real XAML over synthetic packages in a temp folder; the window is never shown.
/// Writes PNGs to out/review/D18-3/ only when VM_REVIEW is set.
/// </summary>
public class DuplicateMorphsPreloadReview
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

    private static VarBuilder Morphs(VarBuilder builder, string folder, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var name = $"{folder} shape {i + 1}";
            builder.AddFile($"Custom/Atom/Person/Morphs/female/{folder}/{name}.vmi", new JsonObject { ["id"] = name, ["displayName"] = name }.ToJsonString())
                .AddFile($"Custom/Atom/Person/Morphs/female/{folder}/{name}.vmb", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(name, 200))));
        }
        return builder;
    }

    private static VarBuilder Neck(VarBuilder builder, string folder, string name, int size) => builder
        .AddFile($"Custom/Atom/Person/Morphs/{folder}/{name}.vmi", new JsonObject { ["id"] = name, ["displayName"] = name }.ToJsonString())
        .AddFile($"Custom/Atom/Person/Morphs/{folder}/{name}.vmb", new byte[size]);

    private static void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (Application.Current is null)
            _ = new Application();
#pragma warning disable WPF0001
        Application.Current!.ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(MainWindow).Assembly.GetName().Name};component/Themes/Shell.xaml") });

        var outDir = Path.Combine(RepoRoot(), "out", "review", "D18-3");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();
        var addon = Directory.CreateDirectory(temp.Combine("VaM", "AddonPackages")).FullName;
        var data = temp.Combine("VarManagerData");
        Morphs(new VarBuilder("Lark", "Faces", 3).WithPreloadMorphs(true), "Lark", 40).Build(addon);
        Morphs(new VarBuilder("Gale", "BodyPack", 2).WithPreloadMorphs(true), "Gale", 25).Build(addon);
        Morphs(new VarBuilder("Moss", "Expressions", 1).WithPreloadMorphs(true), "Moss", 12).Build(addon);
        Morphs(new VarBuilder("Kestrel", "Hana", 1).WithPreloadMorphs(false), "Kestrel", 6).Build(addon);
        Morphs(new VarBuilder("Wren", "Necks", 4), "Wren", 3).Build(addon);
        // One name in two sizes and for two figures, twice in one package, and one shape under two names.
        Neck(Neck(new VarBuilder("Gale", "Necks", 1), "female/Gale", "Thin Neck", 12_344), "female/Zed", "Thin Neck", 12_344).Build(addon);
        Neck(Neck(new VarBuilder("Moss", "Necks", 1), "female/Gale", "Thin Neck", 12_344), "male/Moss", "Thin Neck", 12_360).Build(addon);
        Neck(Neck(new VarBuilder("Wren", "Male", 1), "male/Moss", "Thin Neck", 12_360), "female/Wren", "Thin Neck", 12_328).Build(addon);
        Neck(Neck(new VarBuilder("Lark", "Male", 1), "male/Lark", "Slim Neck", 12_360), "female/Wren", "Thin Neck", 12_328).Build(addon);
        var service = new LibraryService(new IndexStore(data));
        Wait(service.RefreshAsync(new ScanLocations(addon, null, null)));
        var index = service.Current;
        var finder = new DuplicateMorphFinder(new MorphScanner(), new AssetHashCache(data));

        var queued = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(Path.Combine(addon, "Moss.Expressions.1.var")) };
        var section = new DuplicateMorphsSectionViewModel(
            (progress, cancel) => Task.Run(() => finder.Find(index, _ => false, progress, cancel), cancel),
            _ => { },
            _ => Task.FromResult(""),
            (records, turnOn) =>
            {
                foreach (var r in records)
                    queued.Add(Path.GetFullPath(r.Path));
                return Task.FromResult($"Staged {(records.Count == 1 ? "1 package" : $"{records.Count} packages")} to turn preload morphs {(turnOn ? "on" : "off")}. Apply it on the Pending screen; the archive keeps each original");
            },
            () => queued);
        Wait(section.LoadAsync());
        section.Show = DuplicateMorphsSectionViewModel.ShowStartup;

        var ui = new UiState { LastSection = DuplicateMorphsSectionViewModel.SectionKey };
        var shell = new ShellViewModel([section], ui, "Ready");
        var window = new MainWindow(shell, ui);
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        var host = new Border { Child = content, DataContext = shell };
        foreach (var merged in window.Resources.MergedDictionaries)
            foreach (var key in merged.Keys)
                host.Resources[key] = merged[key];
        foreach (var key in window.Resources.Keys)
            host.Resources[key] = window.Resources[key];
        host.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        host.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        host.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");

        Snap(host, 1440, 900, Path.Combine(outDir, "packages.png"));
        // The other two lists (D18-7): file size and figure per row, the detail pane's title and copy labels.
        section.Show = DuplicateMorphsSectionViewModel.ShowSameName;
        section.SelectedItem = section.NameRows.First(r => r.Group.Copies.Count == 3);
        Snap(host, 1440, 900, Path.Combine(outDir, "same-name.png"));
        section.Show = DuplicateMorphsSectionViewModel.ShowSameContent;
        section.SelectedItem = section.ContentRows[0];
        Snap(host, 1440, 900, Path.Combine(outDir, "same-shape.png"));
        section.SelectedItem = null;
        section.Show = DuplicateMorphsSectionViewModel.ShowStartup;
        var grid = Find<DataGrid>(host, g => g.Name == "PackagesGrid")!;
        grid.SelectedItems.Add(section.PackageRows[0]);
        grid.SelectedItems.Add(section.PackageRows[3]);
        grid.SelectedItems.Add(section.PackageRows[4]);
        Snap(host, 1440, 900, Path.Combine(outDir, "selected.png"));
        section.TurnOffSelectedCommand.Execute(null);
        Snap(host, 1440, 900, Path.Combine(outDir, "staged.png"));
        Snap(host, 1100, 800, Path.Combine(outDir, "narrow.png"));
        window.Close();
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found && match(found))
                return found;
            if (Find(child, match) is { } deeper)
                return deeper;
        }
        return null;
    }

    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
    }

    private static void Snap(FrameworkElement root, double width, double height, string path)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            var drain = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => drain.Continue = false);
            Dispatcher.PushFrame(drain);
        }
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
