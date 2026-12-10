using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Shell;

/// <summary>
/// Review output for U2-5: the Library toolbar with the status dropdown and the Ctrl+K hint, and the toast after a drop
/// (staged, no Inbox folder, ignored files), rendered offscreen with RenderTargetBitmap from the real XAML over a
/// synthetic index and synthetic dropped files in a temp folder. The window is created but never shown. Writes PNGs to
/// out/review/U2-5/ only when VM_REVIEW is set.
/// </summary>
public class ToastReview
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

    private static PackageIndex Index(string addon)
    {
        string[] creators = ["Kestrel", "Gale", "Wren", "Moss", "Lark", "Finch"];
        string[] packages = ["Hana", "Bob", "Look", "Grove", "Shoes", "Dress", "Scene"];
        var records = new List<IndexRecord>();
        var n = 0;
        foreach (var creator in creators)
        {
            foreach (var package in packages)
            {
                n++;
                string[] deps = n % 9 == 0 ? [$"Nobody.Gone{n}.latest"] : [];
                records.Add(new IndexRecord
                {
                    Path = Path.Combine(addon, $"{creator}.{package}.1.var"),
                    Location = PackageLocation.AddonPackages,
                    FullName = $"{creator}.{package}.1",
                    Creator = creator,
                    Package = package,
                    Version = 1,
                    Size = (n * 37 % 400 + 5) * 1024L * 1024,
                    Dependencies = deps,
                    AllDependencies = deps,
                });
            }
        }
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

        var outDir = Path.Combine(RepoRoot(), "out", "review", "U2-5");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();
        var data = temp.Combine("VarManagerData");
        var addon = Directory.CreateDirectory(temp.Combine("VaM", "AddonPackages")).FullName;
        var inbox = Directory.CreateDirectory(temp.Combine("Inbox")).FullName;
        var downloads = Directory.CreateDirectory(temp.Combine("Downloads")).FullName;
        var user = new UserStore(data);
        user.Load();

        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, null), new NoVam(), new NoRecycleBin()), new ActionLog(data));
        var queue = new PendingQueue(data, fileOps, new NoVam(), () => new QueueLocations(addon, null, inbox));
        var pending = new PendingSectionViewModel(queue);
        var quick = new QuickApplyViewModel(queue, pending);
        var library = new LibrarySectionViewModel(new ListViewState(), () => addon, user: user) { QuickApply = quick };
        library.Load(Index(addon));
        var inboxSection = new InboxSectionViewModel(queue, _ => [], () => null, () => addon) { QuickApply = quick };
        var settings = new AppSettings();
        var settingsSection = new SettingsSectionViewModel(settings, _ => { }, _ => null, data);
        var ui = new UiState { LastSection = LibrarySectionViewModel.SectionKey };
        var shell = new ShellViewModel([library, inboxSection, pending, settingsSection], ui, "Ready");
        shell.FileDrop = new FileDropHandler(queue, () => (settings.Folders.InboxFolder, null));

        // The window is built but never shown: its content is moved into a host that is rendered offscreen.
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

        // The toolbar: search with its Ctrl+K hint and the status dropdown, then Needs review chosen in it.
        Snap(host, 1440, 820, Path.Combine(outDir, "library_toolbar.png"));
        Snap(host, 1280, 800, Path.Combine(outDir, "library_toolbar_1280.png"));
        library.StatusFilterChoice = LibrarySectionViewModel.StatusFilters[2];
        Snap(host, 1440, 820, Path.Combine(outDir, "library_needs_review_dropdown.png"));
        library.StatusFilterChoice = LibrarySectionViewModel.StatusFilters[0];
        shell.IsDetailPaneOpen = false;
        Snap(host, 900, 700, Path.Combine(outDir, "library_toolbar_900.png"));
        shell.IsDetailPaneOpen = true;

        // No Inbox folder: the toast asks for one, with Open Settings.
        var hana = Write(downloads, "Kestrel.Hana.3.var");
        var bob = Write(downloads, "Gale.Bob.1.var");
        var zip = Write(downloads, "Look preview.zip");
        var png = Write(downloads, "shot.png");
        shell.DropFiles([hana, bob]);
        Snap(host, 1440, 820, Path.Combine(outDir, "toast_no_inbox.png"));
        library.DismissNotice();

        // Only other files: ignored, with a short message.
        settings.Folders.InboxFolder = inbox;
        shell.DropFiles([zip, png]);
        Snap(host, 1440, 820, Path.Combine(outDir, "toast_ignored.png"));
        library.DismissNotice();

        // A mixed drop: the .var files staged, the Inbox open with Apply, the rest named.
        shell.DropFiles([hana, bob, zip]);
        Snap(host, 1440, 820, Path.Combine(outDir, "toast_staged.png"));
        Snap(host, 960, 640, Path.Combine(outDir, "toast_staged_narrow.png"));

        // An error, for the red edge.
        inboxSection.ShowNotice("The dropped files couldn't be staged: access denied.");
        Snap(host, 1440, 820, Path.Combine(outDir, "toast_error.png"));
        window.Close();
    }

    private static string Write(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, "synthetic");
        return path;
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
