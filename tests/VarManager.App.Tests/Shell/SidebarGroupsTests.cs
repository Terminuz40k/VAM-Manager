using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Shell;

/// <summary>U1-1: the sidebar grouped into areas, collapsible, with shared screens at the bottom.</summary>
public class SidebarGroupsTests
{
    private sealed class StubSection(string key, bool pinned = false) : SectionViewModel(key, key, "", pinned);

    /// <summary>Every section the app builds today, in the order App.xaml.cs passes them.</summary>
    private static readonly string[] AppSections =
    [
        LibrarySectionViewModel.SectionKey, LibrarySectionViewModel.LooksSectionKey, AssetsSectionViewModel.SectionKey,
        InboxSectionViewModel.SectionKey, CleanupSectionViewModel.SectionKey, ReportSectionViewModel.SectionKey,
        MissingSectionViewModel.SectionKey, SecuritySectionViewModel.SectionKey, PendingSectionViewModel.SectionKey, LogSectionViewModel.SectionKey,
        SettingsSectionViewModel.SectionKey,
    ];

    private static ShellViewModel Create(UiState ui, params string[] keys) =>
        new(keys.Select(k => (SectionViewModel)new StubSection(k, k == SettingsSectionViewModel.SectionKey)), ui, "status");

    [Fact]
    public void Every_existing_screen_is_in_the_menu_exactly_once()
    {
        var shell = Create(new UiState(), AppSections);

        var shown = shell.Groups.SelectMany(g => g.Sections).Concat(shell.BottomSections).Select(s => s.Key).ToList();
        Assert.Equal(AppSections.Order(), shown.Order());
    }

    [Fact]
    public void Var_Management_lists_the_package_screens_and_the_shared_screens_sit_at_the_bottom()
    {
        var shell = Create(new UiState(), AppSections);

        Assert.Equal([SidebarLayout.VarManagement, SidebarLayout.Tools], shell.Groups.Select(g => g.Key));
        var group = shell.Groups[0];
        Assert.Equal(SidebarLayout.VarManagement, group.Key);
        Assert.Equal("Var Management", group.Title);
        Assert.Equal(["looks", "library", "assets", "inbox", "cleanup", "report", "missing"], group.Sections.Select(s => s.Key));
        Assert.Equal(["pending", "log", "settings"], shell.BottomSections.Select(s => s.Key));
        // U1-4: the Security scan screen sits under Tools.
        Assert.Equal(["security-scan"], shell.Groups[1].Sections.Select(s => s.Key));
    }

    [Fact]
    public void Groups_with_no_built_screen_are_hidden_and_appear_in_order_once_they_have_one()
    {
        var shell = Create(new UiState(), "security-scan", "library", "texture-body-swap", "settings");

        Assert.Equal([SidebarLayout.VarManagement, SidebarLayout.TextureStudio, SidebarLayout.Tools], shell.Groups.Select(g => g.Key));
    }

    [Fact]
    public void A_section_the_layout_does_not_know_joins_the_first_group()
    {
        var shell = Create(new UiState(), "library", "something-new", "settings");

        Assert.Equal(["library", "something-new"], shell.Groups[0].Sections.Select(s => s.Key));
    }

    [Fact]
    public void Groups_start_expanded_for_settings_from_before_U1_1()
    {
        var shell = Create(new UiState { CollapsedSidebarGroups = null }, AppSections);

        Assert.All(shell.Groups, g => Assert.True(g.IsExpanded));
    }

    [Fact]
    public void Collapsing_a_group_is_remembered_and_restored()
    {
        var ui = new UiState();
        var shell = Create(ui, AppSections);

        shell.Groups[0].IsExpanded = false;
        Assert.Equal([SidebarLayout.VarManagement], ui.CollapsedSidebarGroups);

        var again = Create(ui, AppSections);
        Assert.False(again.Groups[0].IsExpanded);

        again.Groups[0].IsExpanded = true;
        Assert.Empty(ui.CollapsedSidebarGroups!);
    }

    [Fact]
    public void Collapsed_state_survives_a_settings_round_trip()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vm-u1-1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new SettingsStore(folder);
            var settings = store.Load().Value;
            settings.Ui.LastSection = "cleanup";
            Create(settings.Ui, AppSections).Groups[0].IsExpanded = false;
            store.Save(settings);

            var loaded = new SettingsStore(folder).Load().Value;
            var shell = Create(loaded.Ui, AppSections);

            Assert.False(shell.Groups[0].IsExpanded);
            Assert.Equal("cleanup", shell.SelectedSection.Key);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_last_section_is_restored_whichever_group_it_is_in()
    {
        foreach (var key in AppSections)
        {
            var ui = new UiState { LastSection = key };
            var shell = Create(ui, AppSections);

            Assert.Equal(key, shell.SelectedSection.Key);
            Assert.True(shell.SelectedSection.IsSelected);
        }
    }

    [Fact]
    public void A_collapsed_group_marks_that_it_holds_the_open_section()
    {
        var shell = Create(new UiState { LastSection = "cleanup" }, AppSections);
        var group = shell.Groups[0];

        Assert.False(group.ShowsHiddenSelection);
        group.IsExpanded = false;
        Assert.True(group.ShowsHiddenSelection);

        shell.BottomSections.Single(s => s.Key == "log").IsSelected = true;
        Assert.False(group.ShowsHiddenSelection);
    }

    [Fact]
    public void Opens_the_first_screen_of_the_first_group_without_a_last_section()
    {
        var shell = Create(new UiState(), AppSections);

        Assert.Equal("looks", shell.SelectedSection.Key);
    }
}
