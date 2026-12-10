using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Builder;
using VarManager.Core.Settings;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>
/// Review output for D17-3: the Package Builder with its check list (dependencies installed, in another version
/// and missing; a file left out with Add it, a case mismatch with Fix, a missing file), rendered offscreen with
/// RenderTargetBitmap from the real XAML over a synthetic VaM folder in a temp folder. The window is created but
/// never shown. Writes PNGs to out/review/D17-3/ only when VM_REVIEW is set.
/// </summary>
public class PackageBuilderCheckReview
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

        var outDir = Path.Combine(RepoRoot(), "out", "review", "D17-3");
        Directory.CreateDirectory(outDir);
        using var temp = new TempDirectory();
        var vam = temp.Combine("VaM");
        void Write(string relative, string text = "x")
        {
            var path = Path.Combine(vam, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        const string scene = "Saves/scene/Alice/Beach.json";
        const string skin = "Custom/Atom/Person/Textures/Alice/faceD.png";
        const string morph = "Custom/Atom/Person/Morphs/female/Alice/Smile.vmi";
        Write(scene, "{ \r\n" + string.Join(", \r\n", new[]
        {
            ("faceDiffuseUrl", skin),
            ("torsoDiffuseUrl", "custom/atom/person/textures/alice/torsoD.png"),
            ("limbsDiffuseUrl", "Custom/Atom/Person/Textures/Alice/limbsD.png"),
            ("uid", morph),
            ("id", "Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam"),
            ("plugin#0", "Bob.Tools.13:/Custom/Scripts/Bob/Tool.cslist"),
            ("id", "Carol.Top.2:/Custom/Clothing/Female/Carol/Top/Top.vam"),
            ("receiverTargetName", "hair:Dana.Hair.5:/Custom/Hair/Female/Dana/Long/Long.vam"),
        }.Select(p => $"   \"{p.Item1}\" : \"{p.Item2}\"")) + "\r\n}");
        Write("Saves/scene/Alice/Beach.jpg");
        Write(skin);
        Write("Custom/Atom/Person/Textures/Alice/torsoD.png");
        Write(morph, "{}");
        Write(morph[..^4] + ".vmb");

        var catalogue = new BuildCatalogue()
            .Add("Bob.Hair", 4, license: "CC BY")
            .Add("Bob.Tools", 13, hasScripts: true, license: "FC")
            .Add("Dana.Hair", 3, license: "CC BY");
        var section = new PackageBuilderSectionViewModel(new PackageProjectStore(temp.Combine("VarManagerData")), () => vam, catalogue: () => catalogue);
        section.OnActivated();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.Creator = "Alice";
        editor.PackageName = "Beach";
        editor.SetIncluded("Saves/scene/Alice", isFolder: true, include: true);
        editor.SetIncluded("Custom/Atom/Person/Textures/Alice/torsoD.png", isFolder: false, include: true);
        Wait(editor.LastWork);
        editor.DismissOffer();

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

        Snap(host, 1440, 1000, Path.Combine(outDir, "files_tab.png"));
        // The second tab of the files card: Check before building.
        Find<TabControl>(host)!.SelectedIndex = 1;
        Snap(host, 1440, 1000, Path.Combine(outDir, "before_check.png"));
        editor.CheckCommand.Execute(null);
        Wait(editor.LastWork);
        Snap(host, 1440, 1000, Path.Combine(outDir, "check.png"));
        Snap(host, 1100, 900, Path.Combine(outDir, "check_narrow.png"));

        editor.CheckIssues.First(i => i.CanAdd).AddCommand.Execute(null);
        Wait(editor.LastWork);
        editor.CheckIssues.First(i => i.CanFix).FixCommand.Execute(null);
        Wait(editor.LastWork);
        Snap(host, 1440, 1000, Path.Combine(outDir, "after_add_and_fix.png"));

        editor.StandardReferenceOption = ReferenceOptions.Exact;
        Snap(host, 1440, 1000, Path.Combine(outDir, "stale.png"));
        window.Close();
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
