using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VarManager.App.Shell;

namespace VarManager.App.Tests.Shell;

/// <summary>U2-5: Ctrl+K (and Ctrl+F, as before) focuses the open screen's search box, on every screen that has one.</summary>
public class SearchShortcutTests
{
    [Theory]
    [InlineData(Key.K, ModifierKeys.Control, true)]
    [InlineData(Key.F, ModifierKeys.Control, true)]
    [InlineData(Key.K, ModifierKeys.None, false)]
    [InlineData(Key.F, ModifierKeys.None, false)]
    [InlineData(Key.K, ModifierKeys.Control | ModifierKeys.Shift, false)]
    [InlineData(Key.A, ModifierKeys.Control, false)]
    public void Ctrl_K_and_Ctrl_F_are_the_search_shortcut(Key key, ModifierKeys modifiers, bool expected) =>
        Assert.Equal(expected, SearchShortcut.IsShortcut(key, modifiers));

    [Fact]
    public void The_main_window_handles_the_shortcut_for_the_open_screen()
    {
        var app = Path.Combine(RepoRoot(), "src", "VarManager.App");
        var code = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        var xaml = File.ReadAllText(Path.Combine(app, "MainWindow.xaml"));

        Assert.Contains("SearchShortcut.IsShortcut(e.Key, Keyboard.Modifiers) && SearchShortcut.Focus(SectionContent)", code);
        Assert.Contains("x:Name=\"SectionContent\" Content=\"{Binding SelectedSection}\"", xaml);
        // The Library's own Ctrl+F handler is gone: one handler for every screen.
        Assert.DoesNotContain("Key.F", File.ReadAllText(Path.Combine(app, "Sections", "LibraryView.xaml.cs")));
    }

    /// <summary>Every screen's search box is marked for the shortcut and shows it.</summary>
    [Fact]
    public void Every_search_box_is_marked_and_shows_the_shortcut()
    {
        var app = Path.Combine(RepoRoot(), "src", "VarManager.App");
        var searchBox = new Regex(@"<TextBox\b[^>]*Text=""\{Binding SearchText\b[^>]*>", RegexOptions.Singleline);
        var found = new List<string>();
        foreach (var file in Directory.GetFiles(app, "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in searchBox.Matches(text))
            {
                var name = Path.GetFileName(file);
                found.Add(name);
                Assert.True(match.Value.Contains("shell:SearchShortcut.IsSearchBox=\"True\""), $"{name}: the search box isn't marked for Ctrl+K.");
                Assert.True(match.Value.Contains("{StaticResource SearchBoxPadding}"), $"{name}: the search box doesn't keep room for the hint.");
                var after = text[(match.Index + match.Length)..];
                var hint = after.IndexOf("Style=\"{StaticResource SearchShortcutHint}\"", StringComparison.Ordinal);
                var gridEnd = after.IndexOf("</Grid>", StringComparison.Ordinal);
                Assert.True(hint >= 0 && hint < gridEnd, $"{name}: the search box doesn't show the shortcut.");
            }
        }
        Assert.Equal(
            ["AssetsView.xaml", "DuplicateMorphsView.xaml", "LibraryView.xaml", "MissingView.xaml", "PackageBuilderView.xaml", "SecurityView.xaml"],
            found.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Focus_finds_the_visible_search_box_and_selects_its_text()
    {
        RunSta(() =>
        {
            var hidden = new TextBox { Visibility = Visibility.Collapsed };
            SearchShortcut.SetIsSearchBox(hidden, true);
            var other = new TextBox();
            var search = new TextBox { Text = "hana" };
            SearchShortcut.SetIsSearchBox(search, true);
            var panel = new StackPanel { Children = { other, hidden, search } };
            // Never shown: IsVisible needs a presentation source, so the panel goes into an HwndSource whose window
            // is created without WS_VISIBLE (style 0), so nothing appears on screen.
            using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("test") { Width = 200, Height = 200, WindowStyle = 0 });
            source.RootVisual = panel;
            panel.UpdateLayout();

            Assert.Same(search, SearchShortcut.Find(panel));
            Assert.True(SearchShortcut.Focus(panel));
            Assert.Equal(4, search.SelectionLength);

            search.Visibility = Visibility.Collapsed;
            panel.UpdateLayout();
            Assert.Null(SearchShortcut.Find(panel));
            Assert.False(SearchShortcut.Focus(panel));
            source.RootVisual = null;
        });
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                action();
            }
            catch (Exception e)
            {
                failure = e;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)));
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
}
