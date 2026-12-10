using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Files;
using VarManager.Core.Health;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Shell;

/// <summary>
/// Review output for U2-2: the main window's content (page header, Library cards, list) rendered offscreen
/// with RenderTargetBitmap from the real XAML, over a synthetic index and a user.json in a temp folder.
/// The window is created but never shown. Writes PNGs to out/review/U2-2/ only when VM_REVIEW is set.
/// </summary>
public class PageHeaderReview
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

    /// <summary>Synthetic packages: mostly healthy, a few with missing dependencies, one unreadable, one installed twice, some archived.</summary>
    private static PackageIndex Index(string root)
    {
        var addon = Path.Combine(root, "VaM", "AddonPackages");
        var archive = Path.Combine(root, "Archive");
        string[] creators = ["Kestrel", "Gale", "Wren", "Moss", "Lark", "Finch", "Velvet", "Heron"];
        string[] packages = ["Hana", "Bob", "Look", "Grove", "Shoes", "Dress", "Scene", "Skin", "Hair", "Pose"];
        var records = new List<IndexRecord>();
        var n = 0;
        foreach (var creator in creators)
        {
            foreach (var package in packages)
            {
                n++;
                var installed = n % 5 != 0;
                string[] deps = n % 11 == 0 ? [$"Nobody.Gone{n}.latest"] : [];
                records.Add(new IndexRecord
                {
                    Path = Path.Combine(installed ? addon : archive, $"{creator}.{package}.1.var"),
                    Location = installed ? PackageLocation.AddonPackages : PackageLocation.Archive,
                    FullName = $"{creator}.{package}.1",
                    Creator = creator,
                    Package = package,
                    Version = 1,
                    Size = (n * 37 % 400 + 5) * 1024L * 1024,
                    Unreadable = n == 7,
                    Dependencies = deps,
                    AllDependencies = deps,
                });
            }
        }
        records.Add(records[2] with { Path = Path.Combine(addon, "Sorted", Path.GetFileName(records[2].Path)) });
        return new PackageIndex(records);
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

        var outDir = Path.Combine(RepoRoot(), "out", "review", "U2-2");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();
        var user = new UserStore(temp.Combine("VarManagerData"));
        user.Load();
        var index = Index(temp.Path);

        var library = new LibrarySectionViewModel(new ListViewState(), () => Path.Combine(temp.Path, "VaM", "AddonPackages"), user: user);
        library.Load(index);
        var looks = new LibrarySectionViewModel(new ListViewState(), () => null, looks: r => new Core.Shared.LookVerdict(r.Package is "Look" or "Hana", "", false), looksOnly: true, user: user);
        looks.Load(index);
        var health = new HealthCheckSectionViewModel((_, _) => Task.FromResult(HealthCheck.Gather(new HealthInputs { Index = index }, DateTimeOffset.Now)), user, _ => { });
        var log = new LogSectionViewModel(() => new ActionLogReadResult([], 0));
        var missing = new MissingSectionViewModel(_ => { });
        missing.Load(index);
        var security = new SecuritySectionViewModel(_ => { });
        security.Load(index);
        var data = temp.Combine("VarManagerData");
        var addon = Directory.CreateDirectory(temp.Combine("VaM", "AddonPackages")).FullName;
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, null), new NoVam(), new NoRecycleBin()), new ActionLog(data));
        var pending = new PendingSectionViewModel(new PendingQueue(data, fileOps, new NoVam(), () => new QueueLocations(addon, null, null)));
        var sections = new SectionViewModel[] { library, looks, missing, security, health, pending, log };
        var ui = new UiState { LastSection = LibrarySectionViewModel.SectionKey };
        var shell = new ShellViewModel(sections, ui, "Ready");

        // The window is built but never shown: its content is moved into a host that is rendered offscreen.
        var window = new MainWindow(shell, ui);
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        var host = new Border { Child = content, DataContext = shell };
        // The window's own resources and the dictionaries it merges (the header buttons, Shell/HeaderActions.xaml).
        foreach (var merged in window.Resources.MergedDictionaries)
            foreach (var key in merged.Keys)
                host.Resources[key] = merged[key];
        foreach (var key in window.Resources.Keys)
            host.Resources[key] = window.Resources[key];
        host.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        host.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        host.SetResourceReference(TextElement.FontFamilyProperty, "TextFont");

        Snap(host, 1920, 1049, Path.Combine(outDir, "library_1920x1080.png"));
        Snap(host, 900, 1049, Path.Combine(outDir, "library_900.png"));
        library.StatusFilter = LibrarySectionViewModel.NeedsReviewFilter;
        Snap(host, 1920, 1049, Path.Combine(outDir, "library_needs_review_1920.png"));
        library.StatusFilter = null;
        shell.IsDetailPaneOpen = false;
        Snap(host, 1280, 760, Path.Combine(outDir, "library_1280_no_detail.png"));
        shell.IsDetailPaneOpen = true;
        foreach (var section in new SectionViewModel[] { looks, health, log, missing, security, pending })
        {
            shell.SelectedSection = section;
            Snap(host, 1440, 500, Path.Combine(outDir, $"header_{section.Key}.png"));
        }
        window.Close();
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
