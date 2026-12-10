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
using VarManager.Core.Security;
using VarManager.Core.Settings;
using VarManager.Core.Strip;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Shell;

/// <summary>
/// Review output for U2-4: the detail pane's header and tabs in Library (a package with dependencies, a missing one,
/// a strip record, a note and users; a healthy one), Looks, Assets and Inbox, a multi-selection and the enlarged
/// preview, rendered offscreen with RenderTargetBitmap from the real XAML over synthetic packages, in a message-only
/// HwndSource (never shown). Writes PNGs to out/review/U2-4/ only when VM_REVIEW is set.
/// </summary>
public class DetailPaneReview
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

    private static IndexRecord Rec(string folder, PackageLocation location, string fullName, IndexContent? content = null, string[]? deps = null,
        string? license = null, string? description = null, SecurityReport? security = null)
    {
        var parts = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(folder, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = parts[0],
            Package = parts[1],
            Version = int.Parse(parts[2]),
            Size = (fullName.Length * 13 % 300 + 4) * 1024L * 1024,
            Dependencies = deps ?? [],
            AllDependencies = deps ?? [],
            Content = content ?? new IndexContent(),
            LicenseType = license,
            Description = description,
            Security = security,
            ModifiedUtc = new DateTime(2026, 11, 20, 18, 30, 0, DateTimeKind.Utc),
        };
    }

    private static bool IsLook(IndexRecord r) => r.Package is "Hana" or "Mira";

    /// <summary>A synthetic thumbnail: a soft gradient picked from the name; "Clean" has none (initials).</summary>
    private static ThumbnailViewModel Thumbnail(IndexRecord record)
    {
        if (record.Package == "Clean")
            return new ThumbnailViewModel(record, (_, _) => Task.FromResult<ImageSource?>(null));
        var hash = (record.Package ?? record.Path).Aggregate(17, (h, c) => h * 31 + c) & 0x7fffffff;
        const int w = 96, h = 120;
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

        var outDir = Path.Combine(RepoRoot(), "out", "review", "U2-4");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();
        var data = temp.Combine("VarManagerData");
        var user = new UserStore(data);
        user.Load();
        var addon = Directory.CreateDirectory(temp.Combine("VaM", "AddonPackages")).FullName;
        var archive = Directory.CreateDirectory(temp.Combine("Archive")).FullName;
        var inbox = Directory.CreateDirectory(temp.Combine("Inbox")).FullName;
        const PackageLocation Installed = PackageLocation.AddonPackages;

        var hair = new WearableItem("Custom/Hair/Female/Kestrel/Hana hair/Hana hair.vam", "Hana hair");
        var flagged = new SecurityReport
        {
            Verdict = SecurityVerdict.Suspicious,
            Flags = [new SecurityFlag("Custom/Scripts/Lark/Cam.cs", 12, "web", "Opens a web connection", SecurityVerdict.Suspicious)],
        };
        var index = new PackageIndex(
        [
            Rec(addon, Installed, "Kestrel.Hana.3", new IndexContent { AppearancePresets = 1, Hair = 1, Morphs = 14, Textures = 6, Wearables = [hair] },
                ["Wren.Skin.1", "Gone.Shoes.2", "Moss.Braids.1"], "CC BY", "A freckled look with her own hair, skin and 14 morphs."),
            Rec(addon, Installed, "Wren.Skin.1", new IndexContent { Textures = 8 }, license: "FC"),
            Rec(archive, PackageLocation.Archive, "Moss.Braids.1", new IndexContent { Hair = 2 }),
            Rec(addon, Installed, "Lark.Evening.1", new IndexContent { Scenes = [new IndexScene("Saves/scene/Evening.json", 2)] }, ["Kestrel.Hana.latest"], security: flagged),
            Rec(addon, Installed, "Finch.Mira.2", new IndexContent { AppearancePresets = 2 }, ["Kestrel.Hana.3"]),
            Rec(addon, Installed, "Gale.Clean.2", new IndexContent { Morphs = 4 }, license: "CC BY-SA"),
            Rec(inbox, PackageLocation.Inbox, "Heron.Dress.1", new IndexContent { Clothing = 3 }, ["Wren.Skin.1", "Nobody.Belt.1"], "PC", "An evening dress in three colours."),
        ]);
        user.SetNote([("Kestrel.Hana", null)], "Normal map missing on the arms, otherwise fine.");
        user.AddTag(["Kestrel.Hana"], "freckles");
        user.AddTag(["Kestrel.Hana"], "redhead");
        user.SetRating(["Kestrel.Hana"], 4);
        user.SetFavorite(["Kestrel.Hana"], true);

        var stripped = new StripRecord
        {
            FullName = "Kestrel.Hana.3",
            StrippedAt = new DateTimeOffset(2026, 11, 4, 22, 10, 0, TimeSpan.Zero),
            Dependencies = [new StrippedDependency { Name = "Old.Plugin.4" }],
            OriginalSha256 = "aa",
            StrippedSha256 = "bb",
            ArchiveCopy = Path.Combine(archive, "Kestrel", "Kestrel.Hana.3.var"),
        };
        var stripper = new StripActions(
            _ => Task.FromResult<IReadOnlyList<StripCandidate>>([]),
            (_, _, _) => throw new InvalidOperationException("The review never plans a strip."),
            _ => "",
            () => new StripSettings())
        {
            Active = r => r.FullName == "Kestrel.Hana.3" ? stripped : null,
        };

        Core.Shared.LookVerdict Looks(IndexRecord r) => new(IsLook(r), "", false);
        var library = new LibrarySectionViewModel(new ListViewState(), () => addon, _ => { }, _ => { }, looks: Looks, thumbnails: Thumbnail, user: user)
        {
            Stripper = stripper,
            // D14-7: what the look bundles, for the Contents tab: a hair whose original is installed and a morph that is its own.
            Bundles = r => Task.FromResult(r.Package != "Hana" ? Core.Debloat.BundleReport.Empty : new Core.Debloat.BundleReport(
            [
                new Core.Debloat.BundledItem(new Core.Debloat.AssetItem(Core.Debloat.AssetKind.Hair, hair.Path, [hair.Path]),
                    Core.Debloat.MatchStatus.Matched, index.Records.First(x => x.Package == "Skin"), 12L << 20, "Wren", false, "Hana hair"),
                new Core.Debloat.BundledItem(new Core.Debloat.AssetItem(Core.Debloat.AssetKind.Morph, "Custom/Atom/Person/Morphs/female/Kestrel/Freckles.vmi", ["Custom/Atom/Person/Morphs/female/Kestrel/Freckles.vmi"]),
                    Core.Debloat.MatchStatus.Unmatched, null, 1L << 20, "Kestrel", true),
            ])),
        };
        library.Load(index);
        var looks = new LibrarySectionViewModel(new ListViewState(), () => addon, _ => { }, _ => { }, looks: Looks, looksOnly: true, thumbnails: Thumbnail, user: user);
        looks.Load(index);
        var assets = new AssetsSectionViewModel(i => AssetCatalog.Build(i, IsLook), (r, _) => Thumbnail(r), library.Open);
        Wait(assets.LoadAsync(index));
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, archive), new NoVam(), new NoRecycleBin()), new ActionLog(data));
        var queue = new PendingQueue(data, fileOps, new NoVam(), () => new QueueLocations(addon, archive, inbox));
        var inboxItems = index.Records.Where(r => r.Location == PackageLocation.Inbox).Select(r => new InboxItem(r, InboxClass.New, [], null, null)).ToList();
        var inboxSection = new InboxSectionViewModel(queue, _ => inboxItems, () => archive, () => addon, thumbnails: Thumbnail)
        {
            TypeOf = r => Core.Sorting.PackageTypeInfo.Of(r, IsLook(r), null),
            OpenInLibrary = library.Open,
        };
        Wait(inboxSection.LoadAsync(index));
        var pending = new PendingSectionViewModel(queue);
        var log = new LogSectionViewModel(() => new ActionLogReadResult([], 0));
        var sections = new SectionViewModel[] { library, looks, assets, inboxSection, pending, log };
        var ui = new UiState { LastSection = LibrarySectionViewModel.SectionKey, DetailPaneWidth = 380 };
        var shell = new ShellViewModel(sections, ui, "Ready");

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
        using var source = new HwndSource(new HwndSourceParameters("U2-4 review") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 1400, Height = 1000 })
        {
            RootVisual = host,
        };

        void Tabs(string name)
        {
            foreach (var tab in DetailPaneState.Tabs)
            {
                shell.DetailPane.Choose(tab);
                Snap(host, 1400, 1000, Path.Combine(outDir, $"{name}_{tab}.png"));
            }
        }

        // Library: a look with dependencies (one missing, one archived), a strip record, a note, tags and users.
        library.IsListMode = true;
        library.Selection.Click(library.Rows.Single(r => r.Package == "Hana"), false, false);
        Tabs("library_hana");
        // A healthy package without a thumbnail, and one with flagged plugin code.
        library.Selection.Click(library.Rows.Single(r => r.Package == "Clean"), false, false);
        Tabs("library_clean");
        library.Selection.Click(library.Rows.Single(r => r.Package == "Evening"), false, false);
        shell.DetailPane.Choose(DetailPaneState.Overview);
        Snap(host, 1400, 1000, Path.Combine(outDir, "library_flagged_overview.png"));
        // A short window: a smaller preview so the tabs show, and the pane scrolls as a whole.
        library.Selection.Click(library.Rows.Single(r => r.Package == "Hana"), false, false);
        Snap(host, 1100, 600, Path.Combine(outDir, "library_hana_short_window.png"));

        // Multi-selection keeps its summary view.
        library.Selection.Click(library.Rows.Single(r => r.Package == "Hana"), false, false);
        library.Selection.Toggle(library.Rows.Single(r => r.Package == "Clean"));
        Snap(host, 1400, 1000, Path.Combine(outDir, "library_multi_selection.png"));

        // The enlarged preview over the window.
        library.Selection.Click(library.Rows.Single(r => r.Package == "Hana"), false, false);
        var detail = Assert.IsType<PackageDetailViewModel>(library.Detail);
        detail.EnlargeCommand.Execute(null);
        Snap(host, 1400, 1000, Path.Combine(outDir, "enlarged_preview.png"));
        shell.DetailPane.CloseEnlargedCommand.Execute(null);

        shell.SelectedSection = looks;
        looks.IsListMode = true;
        looks.Selection.Click(looks.Rows.Single(r => r.Package == "Mira"), false, false);
        Tabs("looks_mira");

        shell.SelectedSection = assets;
        assets.IncludeLooks = true;
        assets.Selected = assets.Tiles.First();
        Tabs("assets_item");

        shell.SelectedSection = inboxSection;
        Snap(host, 1400, 1000, Path.Combine(outDir, "inbox_loading.png"));
        inboxSection.Selection.Click(inboxSection.Rows[0], false, false);
        Tabs("inbox_file");

        source.RootVisual = null;
        window.Close();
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
