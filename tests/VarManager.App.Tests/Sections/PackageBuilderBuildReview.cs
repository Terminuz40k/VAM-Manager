using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Builder;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>
/// Review output for D17-4: the Package Builder's Build tab (not built, problems to confirm, built and waiting in
/// Pending, installed with changed files, the cleanup card), rendered offscreen with RenderTargetBitmap from the
/// real XAML over a synthetic VaM folder in a temp folder. The window is created but never shown. Writes PNGs to
/// out/review/D17-4/ only when VM_REVIEW is set.
/// </summary>
public class PackageBuilderBuildReview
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
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/{typeof(MainWindow).Assembly.GetName().Name};component/Themes/Shell.xaml") });

        var outDir = Path.Combine(RepoRoot(), "out", "review", "D17-4");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();
        var vam = temp.Combine("VaM");
        var addon = Path.Combine(vam, "AddonPackages");
        var archive = temp.Combine("Archive");
        var data = temp.Combine("VarManagerData");
        foreach (var folder in new[] { vam, addon, archive, data })
            Directory.CreateDirectory(folder);
        void Write(string relative, string text = "x")
        {
            var path = Path.Combine(vam, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        const string scene = "Saves/scene/Alice/Beach.json";
        const string skin = "Custom/Atom/Person/Textures/Alice/faceD.png";
        const string torso = "Custom/Atom/Person/Textures/Alice/torsoD.png";
        const string morph = "Custom/Atom/Person/Morphs/female/Alice/Smile.vmi";
        Write(scene, "{ \r\n   \"faceDiffuseUrl\" : \"" + skin + "\", \r\n   \"torsoDiffuseUrl\" : \"" + torso + "\", \r\n   \"uid\" : \"" + morph
            + "\", \r\n   \"id\" : \"Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam\"\r\n}");
        Write("Saves/scene/Alice/Beach.jpg");
        Write(skin, new string('s', 3000));
        Write(torso, new string('t', 5000));
        Write(morph, "{}");
        Write(morph[..^4] + ".vmb");

        var vamProcess = new NoVam();
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, archive), vamProcess, new NoBin()), new ActionLog(data));
        var queue = new PendingQueue(data, fileOps, vamProcess, () => new QueueLocations(addon, archive, null));
        var builds = new PackageBuildService(data, queue, () => new BuildLocations(addon, archive));
        var catalogue = new BuildCatalogue().Add("Bob.Hair", 4, license: "CC BY");
        var section = new PackageBuilderSectionViewModel(new PackageProjectStore(data), () => vam, catalogue: () => catalogue, builds: builds, records: () => []);
        section.OnActivated();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.Creator = "Alice";
        editor.PackageName = "Beach";
        editor.SetIncluded("Saves/scene/Alice", isFolder: true, include: true);
        Wait(editor.LastWork);
        editor.DismissOffer();
        editor.SetIncluded(skin, isFolder: false, include: true);
        editor.SetIncluded(morph, isFolder: false, include: true);
        editor.SetIncluded(morph[..^4] + ".vmb", isFolder: false, include: true);
        Wait(editor.LastWork);

        var ui = new UiState { LastSection = PackageBuilderSectionViewModel.SectionKey };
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

        editor.SelectedTab = PackageProjectEditorViewModel.BuildTab;
        Snap(host, 1440, 1000, Path.Combine(outDir, "1_not_built.png"));

        // The torso texture isn't included: a problem, so Build asks first.
        File.Delete(Path.Combine(vam, torso.Replace('/', Path.DirectorySeparatorChar)));
        editor.BuildCommand.Execute(null);
        Wait(editor.LastWork);
        Snap(host, 1440, 1000, Path.Combine(outDir, "2_confirm_problems.png"));

        editor.BuildAnywayCommand.Execute(null);
        Wait(editor.LastWork);
        Snap(host, 1440, 1000, Path.Combine(outDir, "3_built_in_pending.png"));

        queue.Apply(allowWhileVamRunning: false);
        Write(skin, new string('S', 3000));
        Write("Saves/scene/Alice/Second.json", "{}");
        editor.LibraryChanged();
        Wait(editor.LastWork);
        Snap(host, 1440, 1000, Path.Combine(outDir, "4_installed_with_changes.png"));

        editor.CleanUpCommand.Execute(null);
        Wait(editor.LastWork);
        Snap(host, 1440, 1000, Path.Combine(outDir, "5_cleanup_card.png"));
        Snap(host, 1100, 900, Path.Combine(outDir, "5_cleanup_card_narrow.png"));
        editor.Cleanup!.IncludeRewritten = true;
        Snap(host, 1440, 1000, Path.Combine(outDir, "6_cleanup_with_rewritten.png"));
        editor.Cleanup!.StageCommand.Execute(null);
        Snap(host, 1440, 1000, Path.Combine(outDir, "7_cleanup_staged.png"));
        window.Close();
    }

    private sealed class NoVam : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoBin : IRecycleBin
    {
        public void Send(string path) => File.Delete(path);
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
                return found;
            if (Find<T>(child) is { } deeper)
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
