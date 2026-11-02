using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Shell;

public class ShellSelectionTests
{
    [Fact]
    public void The_status_bar_shows_the_selection_of_the_open_section_only()
    {
        var library = new LibrarySectionViewModel(new ListViewState(), () => @"C:\A");
        library.Load(new PackageIndex(
        [
            new IndexRecord { Path = @"C:\A\X.One.1.var", Location = PackageLocation.AddonPackages, FullName = "X.One.1", Creator = "X", Package = "One", Version = 1, Size = 1000 },
            new IndexRecord { Path = @"C:\A\X.Two.1.var", Location = PackageLocation.AddonPackages, FullName = "X.Two.1", Creator = "X", Package = "Two", Version = 1, Size = 500 },
        ]));
        var log = new LogSectionViewModel(() => new([], 0));
        var shell = new ShellViewModel([library, log], new UiState(), "");

        library.Selection.SelectAll();
        Assert.Equal(2, shell.Library.SelectedCount);
        Assert.Equal(1500, shell.Library.SelectedSize);

        shell.SelectedSection = log;
        Assert.False(shell.Library.HasSelection);

        library.Selection.Clear();
        library.Selection.Toggle(library.Rows[0]);
        Assert.False(shell.Library.HasSelection);

        shell.SelectedSection = library;
        Assert.Equal(1, shell.Library.SelectedCount);
    }
}
