using System.Windows;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Shell;

public class ShellViewModelTests
{
    private static ShellViewModel Create(UiState ui) =>
        new([new LogSectionViewModel(() => new([], 0)), new SettingsSectionViewModel(new AppSettings(), _ => { }, _ => null, "data")], ui, "status");

    [Fact]
    public void Log_and_Settings_are_pinned_to_the_bottom()
    {
        var shell = Create(new UiState());

        Assert.Empty(shell.TopSections);
        Assert.Empty(shell.Groups);
        Assert.Equal(["log", "settings"], shell.BottomSections.Select(s => s.Key));
    }

    [Fact]
    public void Starts_on_the_first_section_by_default()
    {
        var shell = Create(new UiState());

        Assert.Equal("log", shell.SelectedSection.Key);
        Assert.True(shell.SelectedSection.IsSelected);
    }

    [Fact]
    public void Restores_the_last_section()
    {
        var shell = Create(new UiState { LastSection = "settings" });

        Assert.Equal("settings", shell.SelectedSection.Key);
    }

    [Fact]
    public void Unknown_last_section_falls_back_to_the_default()
    {
        var shell = Create(new UiState { LastSection = "library-from-a-future-version" });

        Assert.Equal("log", shell.SelectedSection.Key);
    }

    [Fact]
    public void Selecting_a_section_through_IsSelected_navigates_and_is_remembered()
    {
        var ui = new UiState();
        var shell = Create(ui);
        var settings = shell.BottomSections.Single(s => s.Key == "settings");

        settings.IsSelected = true;

        Assert.Same(settings, shell.SelectedSection);
        Assert.False(shell.BottomSections.Single(s => s.Key == "log").IsSelected);
        Assert.Equal("settings", ui.LastSection);
    }

    [Fact]
    public void Toggling_the_detail_pane_is_remembered_and_keeps_its_width()
    {
        var ui = new UiState { DetailPaneWidth = 400 };
        var shell = Create(ui);

        shell.ToggleDetailPaneCommand.Execute(null);

        Assert.False(shell.IsDetailPaneOpen);
        Assert.True(ui.DetailPaneCollapsed);
        Assert.Equal(0, shell.DetailPaneColumnWidth.Value);

        shell.ToggleDetailPaneCommand.Execute(null);

        Assert.Equal(400, shell.DetailPaneColumnWidth.Value);
        Assert.False(ui.DetailPaneCollapsed);
    }

    [Fact]
    public void Dragging_the_splitter_updates_the_remembered_width_within_limits()
    {
        var ui = new UiState();
        var shell = Create(ui);

        shell.DetailPaneColumnWidth = new GridLength(450);
        Assert.Equal(450, ui.DetailPaneWidth);

        shell.DetailPaneColumnWidth = new GridLength(5000);
        Assert.Equal(ShellViewModel.MaxDetailPaneWidth, ui.DetailPaneWidth);

        shell.DetailPaneColumnWidth = new GridLength(10);
        Assert.Equal(ShellViewModel.MinDetailPaneWidth, ui.DetailPaneWidth);
    }

    [Fact]
    public void Column_width_changes_are_ignored_while_the_pane_is_collapsed()
    {
        var ui = new UiState { DetailPaneWidth = 300, DetailPaneCollapsed = true };
        var shell = Create(ui);

        shell.DetailPaneColumnWidth = new GridLength(0);

        Assert.Equal(300, ui.DetailPaneWidth);
    }

    [Fact]
    public void A_corrupt_saved_width_is_replaced_by_the_default()
    {
        var shell = Create(new UiState { DetailPaneWidth = double.NaN });

        Assert.Equal(UiState.DefaultDetailPaneWidth, shell.DetailPaneWidth);
    }

    [Fact]
    public void Open_Settings_in_an_empty_Library_switches_to_Settings()
    {
        var library = new LibrarySectionViewModel(new ListViewState(), () => null);
        var shell = new ShellViewModel([library, new SettingsSectionViewModel(new AppSettings(), _ => { }, _ => null, "data")], new UiState(), "status");

        Assert.True(library.IsEmpty);
        library.OpenSettingsCommand.Execute(null);

        Assert.Equal("settings", shell.SelectedSection.Key);
        Assert.False(library.IsSelected);
    }
}
