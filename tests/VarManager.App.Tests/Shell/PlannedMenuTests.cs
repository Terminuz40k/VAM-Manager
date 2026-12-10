using System.Reflection;
using System.Text;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.App.TextureStudio;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Shell;

/// <summary>U1-3: planned features listed greyed out in the sidebar, from one data file.</summary>
public class PlannedMenuTests
{
    private sealed class StubSection(string key, bool pinned = false) : SectionViewModel(key, key, "", pinned);

    /// <summary>Every section the app builds today, in the order App.xaml.cs passes them.</summary>
    private static readonly string[] AppSections =
    [
        LibrarySectionViewModel.SectionKey, LibrarySectionViewModel.LooksSectionKey, AssetsSectionViewModel.SectionKey,
        InboxSectionViewModel.SectionKey, CleanupSectionViewModel.SectionKey, ReportSectionViewModel.SectionKey,
        MissingSectionViewModel.SectionKey, PackageBuilderSectionViewModel.SectionKey, SecuritySectionViewModel.SectionKey, DuplicateMorphsSectionViewModel.SectionKey, HealthCheckSectionViewModel.SectionKey, TextureStudioSectionViewModel.SectionKey, PendingSectionViewModel.SectionKey, LogSectionViewModel.SectionKey,
        SettingsSectionViewModel.SectionKey,
    ];

    /// <summary>The key of every real section: the *SectionKey constants on the app's section classes.</summary>
    private static readonly HashSet<string> RealSectionKeys = typeof(SectionViewModel).Assembly.GetTypes()
        .Where(t => typeof(SectionViewModel).IsAssignableFrom(t))
        .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name.EndsWith("SectionKey", StringComparison.Ordinal))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static ShellViewModel Create(UiState ui, IEnumerable<PlannedMenuItem> planned, params string[] keys) =>
        new(keys.Select(k => (SectionViewModel)new StubSection(k, k == SettingsSectionViewModel.SectionKey)), ui, "status", planned: planned);

    private static PlannedMenuItem Item(string id, string group, bool enabled = false, string phase = "Phase 2") =>
        new() { Id = id, Title = id, Group = group, Phase = phase, Enabled = enabled };

    [Fact]
    public void The_data_file_loads_with_unique_ids_titles_and_known_phases()
    {
        var items = PlannedMenu.Load();

        Assert.NotEmpty(items);
        Assert.Equal(items.Count, items.Select(i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(items, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.Title));
            Assert.Contains(i.Phase, new[] { "Phase 2", "Phase 3", "Additions" });
            Assert.True(int.TryParse(i.Glyph, System.Globalization.NumberStyles.HexNumber, null, out _), $"{i.Id}: glyph {i.Glyph}");
        });
    }

    [Fact]
    public void Every_planned_id_is_a_known_future_section_or_if_enabled_a_real_one()
    {
        foreach (var item in PlannedMenu.Load())
        {
            var group = SidebarLayout.Groups.SingleOrDefault(g => g.Key == item.Group);
            Assert.True(group is not null, $"{item.Id}: unknown group '{item.Group}'");
            if (item.Enabled)
            {
                Assert.True(RealSectionKeys.Contains(item.Id), $"{item.Id} is enabled but no section has that key");
            }
            else
            {
                Assert.True(group!.SectionKeys.Contains(item.Id, StringComparer.OrdinalIgnoreCase),
                    $"{item.Id} isn't a key SidebarLayout reserves in {item.Group}");
                Assert.False(RealSectionKeys.Contains(item.Id), $"{item.Id} is built; set enabled to true");
            }
        }
    }

    [Fact]
    public void Every_reserved_menu_key_is_either_built_or_planned()
    {
        var planned = PlannedMenu.Load().Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var key in SidebarLayout.Groups.SelectMany(g => g.SectionKeys))
            Assert.True(RealSectionKeys.Contains(key) || planned.Contains(key), $"{key} is neither a section nor planned");
    }

    [Fact]
    public void The_app_menu_shows_all_four_groups_with_the_planned_features_in_layout_order()
    {
        var shell = Create(new UiState(), PlannedMenu.Load(), AppSections);

        Assert.Equal([SidebarLayout.VarManagement, SidebarLayout.TextureStudio, SidebarLayout.MorphStudio, SidebarLayout.Tools],
            shell.Groups.Select(g => g.Key));
        // T9-1 shipped: one Texture Studio screen (its tabs are body swap, cleanup, brows and convert) heads the group.
        Assert.Equal(["Convert to DAZ"], shell.Groups[1].Planned.Select(p => p.Title));
        Assert.Equal(["texture-studio", "texture-convert-to-daz"],
            shell.Groups[1].Entries.Select(e => e is SectionViewModel s ? s.Key : ((PlannedMenuEntryViewModel)e).Key));
        Assert.Equal(["Import to VaM", "Export to DAZ"], shell.Groups[2].Planned.Select(p => p.Title));
        Assert.Equal(["Strip dependencies", "Bulk strip", "De-bloat", "Extract"],
            shell.Groups[3].Planned.Select(p => p.Title));
        // U1-4 shipped: the real Security scan screen heads Tools in place of its planned entry; D18-2 added Duplicate morphs, D18-5 Health check.
        Assert.Equal(["security-scan", "strip-dependencies", "bulk-strip", "debloat", "duplicate-morphs", "extract", "health-check"],
            shell.Groups[3].Entries.Select(e => e is SectionViewModel s ? s.Key : ((PlannedMenuEntryViewModel)e).Key));

        // D17-2 shipped: the real Package Builder screen ends Var Management in place of its planned entry.
        var varManagement = shell.Groups[0];
        Assert.Equal(["looks", "library", "assets", "inbox", "cleanup", "report", "missing", "package-builder"],
            varManagement.Entries.Select(e => e is SectionViewModel s ? s.Key : ((PlannedMenuEntryViewModel)e).Key));
        Assert.Empty(varManagement.Planned);
    }

    [Fact]
    public void Planned_entries_can_not_be_opened()
    {
        var shell = Create(new UiState { LastSection = "texture-convert-to-daz" }, PlannedMenu.Load(), AppSections);

        // Not a section: the shell can't select it, and a remembered key falls back to the default.
        Assert.Equal("looks", shell.SelectedSection.Key);
        Assert.DoesNotContain(shell.TopSections, s => s.Key == "texture-convert-to-daz");
        Assert.All(shell.Groups.SelectMany(g => g.Planned), p => Assert.False(p.CanOpen));
        Assert.Equal(["texture-studio"], shell.Groups[1].Sections.Select(s => s.Key));
    }

    [Fact]
    public void Hovering_a_planned_entry_says_Planned_and_its_phase()
    {
        var entries = Create(new UiState(), PlannedMenu.Load(), AppSections).Groups.SelectMany(g => g.Planned).ToList();

        Assert.Equal("Planned · Phase 3", entries.Single(p => p.Title == "Convert to DAZ").ToolTip);
        Assert.Equal("Planned · Phase 3", entries.Single(p => p.Title == "Export to DAZ").ToolTip);
        Assert.DoesNotContain(entries, p => p.Title == "Package Builder");
        Assert.StartsWith("Planned · Additions\n", entries.Single(p => p.Title == "Bulk strip").ToolTip);
    }

    [Fact]
    public void Enabling_a_planned_feature_shows_its_section_in_place_of_the_greyed_entry()
    {
        var keys = AppSections.Append("texture-convert-to-daz").ToArray();

        var waiting = Create(new UiState(), [Item("texture-convert-to-daz", SidebarLayout.TextureStudio)], keys);
        Assert.Equal(["texture-convert-to-daz"], waiting.Groups[1].Planned.Select(p => p.Key));
        Assert.DoesNotContain(waiting.TopSections, s => s.Key == "texture-convert-to-daz");

        var shipped = Create(new UiState(), [Item("texture-convert-to-daz", SidebarLayout.TextureStudio, enabled: true)], keys);
        var group = shipped.Groups[1];
        Assert.Empty(group.Planned);
        Assert.Equal(["texture-studio", "texture-convert-to-daz"], group.Sections.Select(s => s.Key));
        Assert.IsAssignableFrom<SectionViewModel>(group.Entries[1]);
        shipped.TopSections.Single(s => s.Key == "texture-convert-to-daz").IsSelected = true;
        Assert.Equal("texture-convert-to-daz", shipped.SelectedSection.Key);
    }

    [Fact]
    public void A_planned_entry_the_layout_does_not_list_goes_last_in_its_group()
    {
        var shell = Create(new UiState(), [Item("tools-something", SidebarLayout.Tools), Item("health-check", SidebarLayout.Tools)], AppSections);

        Assert.Equal(["health-check", "tools-something"], shell.Groups.Single(g => g.Key == SidebarLayout.Tools).Planned.Select(p => p.Key));
    }

    [Fact]
    public void Collapsing_a_group_of_planned_entries_is_remembered()
    {
        var ui = new UiState();
        Create(ui, PlannedMenu.Load(), AppSections).Groups.Single(g => g.Key == SidebarLayout.MorphStudio).IsExpanded = false;

        Assert.False(Create(ui, PlannedMenu.Load(), AppSections).Groups.Single(g => g.Key == SidebarLayout.MorphStudio).IsExpanded);
    }

    [Fact]
    public void A_broken_data_file_lists_nothing_instead_of_crashing()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("{ \"items\": [ { \"id\": "));

        Assert.Empty(PlannedMenu.Parse(stream));
    }

    [Fact]
    public void A_null_entry_in_the_data_file_is_skipped()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(
            "{ \"items\": [ null, { \"id\": \"a\", \"title\": \"A\", \"group\": \"tools\", \"phase\": \"Additions\" } ] }"));

        Assert.Equal("a", Assert.Single(PlannedMenu.Parse(stream)).Id);
    }

    [Fact]
    public void The_data_file_allows_comments_and_trailing_commas()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(
            "// note\n{ \"schemaVersion\": 1, \"items\": [ { \"id\": \"a\", \"title\": \"A\", \"group\": \"tools\", \"phase\": \"Additions\", }, ], }"));

        var item = Assert.Single(PlannedMenu.Parse(stream));
        Assert.Equal("a", item.Id);
        Assert.Equal("", item.GlyphText);
    }
}
