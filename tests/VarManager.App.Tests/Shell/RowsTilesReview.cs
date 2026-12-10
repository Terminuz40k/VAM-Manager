using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.App.Thumbnails;
using VarManager.Core.Assets;
using VarManager.Core.Files;
using VarManager.Core.Inbox;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.Shared;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Shell;

/// <summary>
/// Review output for U2-3: list rows, tiles and type badges in Library (list and grid), Looks, Assets and Inbox,
/// rendered offscreen with RenderTargetBitmap from the real XAML over synthetic packages. The content is hosted in a
/// message-only HwndSource (never shown) so the views get their Loaded event and build their row styles. Writes PNGs
/// to out/review/U2-3/ only when VM_REVIEW is set.
/// </summary>
public class RowsTilesReview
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

    // Package names and what they hold, so every badge type shows up.
    private static readonly (string Name, IndexContent Content)[] Kinds =
    [
        ("Hana", new IndexContent { AppearancePresets = 1, Hair = 1, Wearables = [new WearableItem("Custom/Hair/Female/X/Hana hair/Hana hair.vam", "Hana hair")] }),
        ("Bob", new IndexContent { Hair = 2 }),
        ("Grove", new IndexContent { Scenes = [new IndexScene("Saves/scene/Grove.json", 2)] }),
        ("Sneakers", new IndexContent { Clothing = 1, Wearables = [new WearableItem("Custom/Clothing/Female/X/Sneakers/Sneakers.vam", "Sneakers")] }),
        ("Skin", new IndexContent { Textures = 6 }),
        ("Curves", new IndexContent { Morphs = 12 }),
        ("Pose", new IndexContent { AppearancePresets = 3 }),
        ("Misc", new IndexContent()),
        ("Evening dress with a long name", new IndexContent { Clothing = 3 }),
        ("Ponytail", new IndexContent { Hair = 1, Wearables = [new WearableItem("Custom/Hair/Female/X/Ponytail/Ponytail.vam", "Ponytail")] }),
    ];

    private static bool IsLook(IndexRecord r) => r.Package is "Hana";

    private static PackageIndex Index(string root)
    {
        var addon = Path.Combine(root, "VaM", "AddonPackages");
        var archive = Path.Combine(root, "Archive");
        var keep = Path.Combine(root, "Keep");
        string[] creators = ["Kestrel", "Gale", "Wren", "Moss", "Lark", "Finch"];
        var records = new List<IndexRecord>();
        var n = 0;
        foreach (var creator in creators)
        {
            foreach (var (package, content) in Kinds)
            {
                n++;
                var location = n % 13 == 0 ? PackageLocation.Keep : n % 5 == 3 ? PackageLocation.Archive : PackageLocation.AddonPackages;
                var folder = location switch { PackageLocation.Keep => keep, PackageLocation.Archive => archive, _ => addon };
                string[] deps = n % 11 == 0 ? [$"Nobody.Gone{n}.latest"] : [];
                var version = n % 4 + 1;
                records.Add(new IndexRecord
                {
                    Path = Path.Combine(folder, $"{creator}.{package}.{version}.var"),
                    Location = location,
                    FullName = $"{creator}.{package}.{version}",
                    Creator = creator,
                    Package = package,
                    Version = version,
                    Size = (n * 37 % 400 + 5) * 1024L * 1024,
                    Unreadable = n == 7,
                    Dependencies = deps,
                    AllDependencies = deps,
                    Content = content,
                });
            }
        }
        // An installed package that the archive holds too.
        records.Add(records[1] with { Path = Path.Combine(archive, Path.GetFileName(records[1].Path)), Location = PackageLocation.Archive });
        // Inbox files: a new look, an update, and one whose name isn't Creator.Package.Version.
        var inbox = Path.Combine(root, "Inbox");
        records.Add(new IndexRecord { Path = Path.Combine(inbox, "Heron.Hana.1.var"), Location = PackageLocation.Inbox, FullName = "Heron.Hana.1", Creator = "Heron", Package = "Hana", Version = 1, Size = 80L << 20, Content = Kinds[0].Content });
        records.Add(new IndexRecord { Path = Path.Combine(inbox, "Kestrel.Curves.9.var"), Location = PackageLocation.Inbox, FullName = "Kestrel.Curves.9", Creator = "Kestrel", Package = "Curves", Version = 9, Size = 4L << 20, Content = Kinds[5].Content });
        records.Add(new IndexRecord { Path = Path.Combine(inbox, "Heron.Grove.2.var"), Location = PackageLocation.Inbox, FullName = "Heron.Grove.2", Creator = "Heron", Package = "Grove", Version = 2, Size = 300L << 20, Content = Kinds[2].Content });
        records.Add(new IndexRecord { Path = Path.Combine(inbox, "some download (1).var"), Location = PackageLocation.Inbox, Size = 12L << 20 });
        return new PackageIndex(records);
    }

    /// <summary>A synthetic thumbnail: a soft two-colour gradient, picked from the name; every third package has none (initials).</summary>
    private static ThumbnailViewModel Thumbnail(IndexRecord record)
    {
        var hash = (record.Package ?? record.Path).Aggregate(17, (h, c) => h * 31 + c) & 0x7fffffff;
        if (hash % 3 == 0)
            return new ThumbnailViewModel(record, (_, _) => Task.FromResult<ImageSource?>(null));
        const int w = 64, h = 80;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                pixels[i] = (byte)(60 + (hash % 120) * y / h);
                pixels[i + 1] = (byte)(50 + (hash / 7 % 100) * x / w);
                pixels[i + 2] = (byte)(90 + hash / 13 % 120);
                pixels[i + 3] = 255;
            }
        }
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        bitmap.Freeze();
        return new ThumbnailViewModel(record, (_, _) => Task.FromResult<ImageSource?>(bitmap));
    }

    private static void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (Application.Current is null)
            _ = new Application();
#pragma warning disable WPF0001
        Application.Current!.ThemeMode = ThemeMode.Dark;
#pragma warning restore WPF0001
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(MainWindow).Assembly.GetName().Name};component/Themes/Shell.xaml") });

        var outDir = Path.Combine(RepoRoot(), "out", "review", "U2-3");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();
        var data = temp.Combine("VarManagerData");
        var user = new UserStore(data);
        user.Load();
        var index = Index(temp.Path);
        var addon = Directory.CreateDirectory(temp.Combine("VaM", "AddonPackages")).FullName;
        var archive = Directory.CreateDirectory(temp.Combine("Archive")).FullName;
        var inbox = Directory.CreateDirectory(temp.Combine("Inbox")).FullName;

        Core.Shared.LookVerdict Looks(IndexRecord r) => new(IsLook(r), "", false);
        var library = new LibrarySectionViewModel(new ListViewState(), () => addon, looks: Looks, thumbnails: Thumbnail, user: user);
        library.Load(index);
        var looks = new LibrarySectionViewModel(new ListViewState(), () => addon, looks: Looks, looksOnly: true, thumbnails: Thumbnail, user: user);
        looks.Load(index);
        var assets = new AssetsSectionViewModel(i => AssetCatalog.Build(i, IsLook), (r, _) => Thumbnail(r));
        Wait(assets.LoadAsync(index));
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, archive), new NoVam(), new NoRecycleBin()), new ActionLog(data));
        var queue = new PendingQueue(data, fileOps, new NoVam(), () => new QueueLocations(addon, archive, inbox));
        var inboxItems = index.Records.Where(r => r.Location == PackageLocation.Inbox).Select(r => new InboxItem(r,
            r.Package is null ? InboxClass.Unrecognised : r.Package == "Curves" ? InboxClass.NewerVersion : InboxClass.New, [], null,
            r.Package == "Curves" ? index.Records.First(x => x.Package == "Curves" && x.Location == PackageLocation.AddonPackages) : null)).ToList();
        var inboxSection = new InboxSectionViewModel(queue, _ => inboxItems, () => archive, () => addon, thumbnails: Thumbnail, state: new ListViewState { ViewMode = LibrarySectionViewModel.GridMode })
        {
            TypeOf = r => Core.Sorting.PackageTypeInfo.Of(r, IsLook(r), null),
        };
        Wait(inboxSection.LoadAsync(index));
        var pending = new PendingSectionViewModel(queue);
        var log = new LogSectionViewModel(() => new ActionLogReadResult([], 0));
        var sections = new SectionViewModel[] { library, looks, assets, inboxSection, pending, log };
        var ui = new UiState { LastSection = LibrarySectionViewModel.SectionKey };
        var shell = new ShellViewModel(sections, ui, "Ready");

        // The window is built but never shown: its content is moved into a host in a message-only HwndSource.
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
        using var source = new HwndSource(new HwndSourceParameters("U2-3 review") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 1600, Height = 1000 })
        {
            RootVisual = host,
        };

        // Library list: a selected row (the orange bar), a second one so every checkbox shows, sorted by creator.
        library.IsListMode = true;
        library.Selection.Click(library.Rows[1], false, false);
        library.Selection.Toggle(library.Rows[4]);
        Snap(host, 1600, 1000, Path.Combine(outDir, "library_list_1600.png"));
        Snap(host, 1100, 800, Path.Combine(outDir, "library_list_1100.png"));
        library.SortBy(LibrarySectionViewModel.TypeColumn);
        Snap(host, 1600, 1000, Path.Combine(outDir, "library_list_sorted_by_type.png"));
        library.SortBy(LibrarySectionViewModel.CreatorColumn);

        // Library grid: the same selection carried over.
        library.IsGridMode = true;
        Snap(host, 1600, 1000, Path.Combine(outDir, "library_grid_1600.png"));
        library.TileSize = LibrarySectionViewModel.MinTileSize;
        Snap(host, 1600, 1000, Path.Combine(outDir, "library_grid_smallest_tiles.png"));
        library.TileSize = LibrarySectionViewModel.MaxTileSize;
        Snap(host, 1600, 1000, Path.Combine(outDir, "library_grid_largest_tiles.png"));
        library.TileSize = LibrarySectionViewModel.DefaultTileSize;

        shell.SelectedSection = looks;
        looks.IsGridMode = true;
        Snap(host, 1600, 1000, Path.Combine(outDir, "looks_grid.png"));
        looks.Selection.Click(looks.Rows[0], false, false);
        Snap(host, 1600, 1000, Path.Combine(outDir, "looks_grid.png"));

        shell.SelectedSection = assets;
        assets.IncludeLooks = true;
        Snap(host, 1600, 1000, Path.Combine(outDir, "assets_grid.png"));

        shell.SelectedSection = inboxSection;
        Snap(host, 1600, 1000, Path.Combine(outDir, "inbox_grid.png")); // the view loads first, as when you open the screen
        inboxSection.Selection.Click(inboxSection.Rows[1], false, false);
        Snap(host, 1600, 1000, Path.Combine(outDir, "inbox_grid.png"));
        inboxSection.IsListMode = true;
        Snap(host, 1600, 1000, Path.Combine(outDir, "inbox_list.png"));

        // Scrolling 10,000 packages page by page in both modes, with layout and a render of each page: logged, not asserted.
        var big = new PackageIndex(Enumerable.Range(1, 10_000).Select(i => new IndexRecord
        {
            Path = Path.Combine(addon, $"C{i % 300}.P{i:D5}.1.var"),
            Location = PackageLocation.AddonPackages,
            FullName = $"C{i % 300}.P{i:D5}.1",
            Creator = $"C{i % 300}",
            Package = $"P{i:D5}",
            Version = 1,
            Size = i * 1024L,
            Content = Kinds[i % Kinds.Length].Content,
        }));
        library.Selection.Clear();
        library.Load(big);
        shell.SelectedSection = library;
        var lines = new List<string>();
        foreach (var grid in new[] { false, true })
        {
            library.IsGridMode = grid;
            Snap(host, 1600, 1000, Path.Combine(outDir, grid ? "scroll_grid_start.png" : "scroll_list_start.png"));
            var viewer = Descendants<ScrollViewer>(host).Where(v => v.IsVisible && v.ScrollableHeight > 10_000).OrderByDescending(v => v.ScrollableHeight).First();
            var pages = 0;
            var layout = new System.Diagnostics.Stopwatch();
            var render = new System.Diagnostics.Stopwatch();
            for (var offset = 0.0; offset < viewer.ScrollableHeight && pages < 200; offset += viewer.ViewportHeight)
            {
                layout.Start();
                viewer.ScrollToVerticalOffset(offset);
                host.UpdateLayout();
                layout.Stop();
                render.Start();
                new RenderTargetBitmap(1600, 1000, 96, 96, PixelFormats.Pbgra32).Render(host);
                render.Stop();
                pages++;
            }
            lines.Add($"{(grid ? "grid" : "list")}: {pages} pages of {viewer.ViewportHeight:N0} px: {layout.ElapsedMilliseconds / (double)pages:N1} ms per page to realize and lay out the new rows, "
                + $"{render.ElapsedMilliseconds / (double)pages:N1} ms to render the whole window in software");
            Snap(host, 1600, 1000, Path.Combine(outDir, grid ? "scroll_grid_end.png" : "scroll_list_end.png"));
        }
        File.WriteAllLines(Path.Combine(outDir, "scroll.txt"), lines);

        source.RootVisual = null;
        window.Close();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
                yield return found;
            foreach (var deeper in Descendants<T>(child))
                yield return deeper;
        }
    }

    private static void Wait(Task task)
    {
        while (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
    }

    private sealed class NoVam : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("The review render never deletes anything.");
    }

    private static void Snap(FrameworkElement root, double width, double height, string path)
    {
        for (var pass = 0; pass < 4; pass++)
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
