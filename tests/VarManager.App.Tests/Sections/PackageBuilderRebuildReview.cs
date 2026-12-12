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
/// Review output for D17-6: the Package Builder's tab strip (100%, 150% and a narrow window), and a built project
/// whose originals were cleaned up: kept in the archive, changed, files that can't be found. Rendered offscreen
/// from the real XAML over synthetic folders; the window is created but never shown. Writes PNGs to
/// out/review/D17-6/ only when VM_REVIEW is set; VM_REVIEW=before renders only the tab strip, as "before".
/// </summary>
public class PackageBuilderRebuildReview
{
    private static readonly string? Mode = Environment.GetEnvironmentVariable("VM_REVIEW");

    private sealed class ReviewFactAttribute : FactAttribute
    {
        public ReviewFactAttribute()
        {
            if (Mode is not { Length: > 0 })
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

        var outDir = Path.Combine(RepoRoot(), "out", "review", "D17-6");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();
        var vam = temp.Combine("VaM");
        var addon = Path.Combine(vam, "AddonPackages");
        var archive = temp.Combine("Archive");
        var data = temp.Combine("VarManagerData");
        foreach (var folder in new[] { vam, addon, archive, data })
            Directory.CreateDirectory(folder);
        string Full(string relative) => Path.Combine(vam, relative.Replace('/', Path.DirectorySeparatorChar));
        void Write(string relative, string text = "x")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
            File.WriteAllText(Full(relative), text);
        }
        const string skin = "Custom/Atom/Person/Textures/Alice/faceD.png";
        const string torso = "Custom/Atom/Person/Textures/Alice/torsoD.png";
        Write("Saves/scene/Alice/Beach.json", "{ \r\n   \"faceDiffuseUrl\" : \"" + skin + "\", \r\n   \"torsoDiffuseUrl\" : \"" + torso + "\"\r\n}");
        Write("Saves/scene/Alice/Beach.jpg");
        Write(skin, new string('s', 3000));
        Write(torso, new string('t', 5000));

        var vamProcess = new NoVam();
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, archive, vam), vamProcess, new NoBin()), new ActionLog(data));
        Action<string>? hashing = null;
        var queue = new PendingQueue(data, fileOps, vamProcess, () => new QueueLocations(addon, archive, null, VamRoot: vam));
        var builds = new PackageBuildService(data, queue, () => new BuildLocations(addon, archive), hash: path =>
        {
            hashing?.Invoke(path);
            return FileHash.Sha256(path);
        });
        var section = new PackageBuilderSectionViewModel(new PackageProjectStore(data), () => vam, catalogue: () => BuildCatalogue.Empty, builds: builds, records: () => []);
        section.OnActivated();
        var pending = new PendingSectionViewModel(queue, _ => throw new InvalidOperationException("The project list is in use."), () => new QueueLocations(addon, archive, null, VamRoot: vam));
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.Creator = "Alice";
        editor.PackageName = "Beach";
        editor.SetIncluded("Saves/scene/Alice", isFolder: true, include: true);
        editor.SetIncluded(skin, isFolder: false, include: true);
        editor.SetIncluded(torso, isFolder: false, include: true);
        Wait(editor.LastWork);

        var ui = new UiState { LastSection = PackageBuilderSectionViewModel.SectionKey };
        var shell = new ShellViewModel([section, pending], ui, "Ready");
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
        void Shot(string name, double width = 1440, double height = 1000, double scale = 1) => Snap(host, width, height, scale, Path.Combine(outDir, name + ".png"));

        var label = Mode == "before" ? "before" : "after";
        Shot($"tabs_{label}_100");
        Shot($"tabs_{label}_150", 1280, 720, 1.5);
        Shot($"tabs_{label}_narrow", 1100, 800);
        if (Mode == "before")
        {
            window.Close();
            return;
        }

        foreach (var node in editor.Roots)
        {
            node.IsExpanded = true;
            Wait(editor.LastWork);
        }
        editor.CheckCommand.Execute(null);
        Wait(editor.LastWork);
        editor.SelectedTab = 1;
        Shot("1_check_tab");

        editor.BuildCommand.Execute(null);
        Wait(editor.LastWork);
        Shot("2_built");

        section.Applied(queue.Apply(allowWhileVamRunning: false));
        editor.LibraryChanged();
        Wait(editor.LastWork);
        editor.CleanUpCommand.Execute(null);
        Wait(editor.LastWork);
        editor.Cleanup!.IncludeRewritten = true;
        Shot("3_cleanup_card");
        editor.Cleanup.StageCommand.Execute(null);
        section.Applied(queue.Apply(allowWhileVamRunning: false));
        editor.LibraryChanged();
        Wait(editor.LastWork);
        Shot("4_cleaned_up_build_tab");
        Shot("4_cleaned_up_build_tab_150", 1280, 720, 1.5);

        editor.SelectedTab = PackageProjectEditorViewModel.FilesTab;
        var saves = editor.Roots.Single(r => r.Name == "Saves");
        foreach (var name in new[] { "scene", "Alice" })
        {
            saves = saves.Children.Single(c => c.Name == name);
            saves.IsExpanded = true;
            Wait(editor.LastWork);
        }
        Shot("5_cleaned_up_files_tab");
        Shot("5_cleaned_up_files_tab_narrow", 1100, 800);

        // The archive's files are checked again (other dates): how far it is, with Cancel.
        var day = 0;
        foreach (var copy in Directory.EnumerateFiles(archive, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(copy, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(++day));
        using (var go = new ManualResetEventSlim())
        {
            hashing = path =>
            {
                if (path.EndsWith("faceD.png", StringComparison.Ordinal))
                    go.Wait();
            };
            editor.CheckCommand.Execute(null);
            Wait(Task.Delay(500));
            Shot("9_checking_archived_files");
            Shot("9_checking_archived_files_narrow", 1100, 800);
            go.Set();
            Wait(editor.LastWork);
            hashing = null;
        }

        // Put back, then one renamed: shown, and the build asks. Undone by putting everything back as it was.
        editor.PutBackCommand.Execute(null);
        section.Applied(queue.Apply(allowWhileVamRunning: false));
        File.Move(Full("Saves/scene/Alice/Beach.jpg"), Full("Saves/scene/Alice/Beach at night.jpg"));
        editor.LibraryChanged();
        Wait(editor.LastWork);
        editor.SelectedTab = PackageProjectEditorViewModel.FilesTab;
        Shot("10_renamed_after_put_back_files_tab");
        editor.BuildCommand.Execute(null);
        Wait(editor.LastWork);
        Shot("11_renamed_after_put_back_asks");
        Shot("11_renamed_after_put_back_asks_150", 1280, 1000, 1.5);
        Shot("11_renamed_after_put_back_asks_narrow", 1100, 1000);
        editor.CancelBuildCommand.Execute(null);
        File.Move(Full("Saves/scene/Alice/Beach at night.jpg"), Full("Saves/scene/Alice/Beach.jpg"));
        editor.LibraryChanged();
        Wait(editor.LastWork);
        editor.CleanUpCommand.Execute(null);
        Wait(editor.LastWork);
        editor.Cleanup!.IncludeRewritten = true;
        editor.Cleanup.StageCommand.Execute(null);
        section.Applied(queue.Apply(allowWhileVamRunning: false));
        editor.LibraryChanged();
        Wait(editor.LastWork);

        // A new scene names a texture that was taken out of the project: said as it is, with Add it.
        Write("Saves/scene/Alice/Second.json", "{ \r\n   \"faceDiffuseUrl\" : \"" + skin + "\", \r\n   \"torsoDiffuseUrl\" : \"" + torso + "\"\r\n}");
        editor.SetIncluded(torso, isFolder: false, include: false);
        Wait(editor.LastWork);
        editor.CheckCommand.Execute(null);
        Wait(editor.LastWork);
        editor.SelectedTab = 1;
        Shot("6_check_taken_out_file");
        File.Delete(Full("Saves/scene/Alice/Second.json"));
        editor.BuildCommand.Execute(null);
        Wait(editor.LastWork);
        Shot("12_built_with_link_to_taken_out_file");

        // The archived copy of the skin is something else now: found nowhere, so the build asks.
        var archivedSkin = Path.Combine(archive, "Alice", "_loose", "Alice.Beach.1", skin.Replace('/', Path.DirectorySeparatorChar));
        File.WriteAllText(archivedSkin, "another file");
        editor.BuildCommand.Execute(null);
        Wait(editor.LastWork);
        Shot("7_not_found_asks");
        editor.LibraryChanged();
        Wait(editor.LastWork);
        editor.SelectedTab = PackageProjectEditorViewModel.FilesTab;
        Shot("8_not_found_files_tab");

        // An Apply whose list couldn't be saved, and that the app couldn't note: both said, above the results.
        Write("Saves/scene/Alice/Extra.json");
        queue.Clear();
        queue.Stage("Put back", "Put back faceD.png", [PendingStep.Copy(Full("Saves/scene/Alice/Extra.json"), Path.Combine(archive, "Extra.json"))]);
        shell.SelectedSection = pending;
        using (new FileStream(Path.Combine(data, PendingQueue.FileName + ".tmp"), FileMode.Create, FileAccess.Write, FileShare.None))
            Wait(pending.RunAsync(dryRun: false, allowWhileVamRunning: false));
        Shot("13_pending_error");
        Shot("13_pending_error_150", 1280, 720, 1.5);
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

    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
    }

    /// <param name="width">In device-independent units, so a 1920 px window at 150% is 1280.</param>
    private static void Snap(FrameworkElement root, double width, double height, double scale, string path)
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
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
