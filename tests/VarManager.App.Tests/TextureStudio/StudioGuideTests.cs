using System.Text.RegularExpressions;
using VarManager.App.Sections;
using VarManager.App.TextureStudio;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-8: each Texture Studio tab's guide in the detail pane: it follows the selected tab, keeps Cleanup's
/// list below it, covers what every guide must, and names only labels the screen really shows.
/// </summary>
public class StudioGuideTests : IDisposable
{
    private readonly StudioFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private TextureStudioSectionViewModel Studio => _fixture.Studio;

    [Fact]
    public void The_detail_pane_shows_the_selected_tabs_guide_and_changes_with_the_tab()
    {
        Assert.True(Studio.HasDetail);
        foreach (var tab in Studio.Tabs.Concat(Studio.Tabs.Reverse()))
        {
            Studio.SelectedTab = tab;
            var detail = Assert.IsType<StudioDetailViewModel>(Studio.Detail);
            Assert.Same(tab, detail.Tab);
            Assert.Equal(tab.Key, detail.Guide.Key);
            Assert.Equal(tab.Title, detail.Guide.Title);
            Assert.Equal("How to use " + tab.Title, detail.Guide.Header);
            // Cleanup keeps its list of changes (T7-7) below the guide; the other tabs have only the guide.
            Assert.Same(tab == Studio.Cleanup ? Studio.Cleanup.Details : null, detail.Extra);
            Assert.Equal(tab == Studio.Cleanup, detail.HasExtra);
        }
    }

    [Fact]
    public void Each_tab_keeps_one_detail_so_the_pane_doesnt_rebuild_on_every_switch()
    {
        Studio.SelectedTab = Studio.Brows;
        var brows = Studio.Detail;
        Studio.SelectedTab = Studio.Convert;
        Assert.NotSame(brows, Studio.Detail);
        Studio.SelectedTab = Studio.Brows;
        Assert.Same(brows, Studio.Detail);
    }

    [Fact]
    public void Folding_the_guide_is_remembered_in_the_settings_ui_state_and_shared_by_every_tab()
    {
        var ui = new UiState();
        Assert.False(ui.StudioGuideCollapsed);
        Studio.DetailPane = new DetailPaneState(ui);
        Assert.True(Studio.StudioDetail.Pane.IsStudioGuideExpanded);

        Studio.StudioDetail.Pane.IsStudioGuideExpanded = false;
        Assert.True(ui.StudioGuideCollapsed);
        Studio.SelectedTab = Studio.Convert;
        Assert.False(Studio.StudioDetail.Pane.IsStudioGuideExpanded);

        // Settings from before T9-8 have no such field: the guide opens.
        var loaded = System.Text.Json.JsonSerializer.Deserialize<UiState>("""{ "DetailTab": "overview" }""")!;
        Assert.True(new DetailPaneState(loaded).IsStudioGuideExpanded);
    }

    private static readonly string[] Keys = ["body-swap", "cleanup", "brows", "convert"];

    /// <summary>The job tabs and the Skin Builder (T13-2), which has a guide too.</summary>
    public static TheoryData<string> TabKeys => new([.. Keys, SkinBuilderViewModel.TabKey]);

    [Fact]
    public void Every_tab_on_the_screen_has_a_guide_of_its_own()
    {
        Assert.Equal(Keys, Studio.Tabs.Select(t => t.Key));
        foreach (var tab in Studio.Tabs)
            Assert.DoesNotContain("no guide", StudioGuide.For(tab.Key, tab.Title).Blocks[0].Text);
        Assert.DoesNotContain("no guide", StudioGuide.For(Studio.SkinBuilder.Key, Studio.SkinBuilder.Title).Blocks[0].Text);
        Assert.Contains("no guide", StudioGuide.For("not-a-tab", "Other").Blocks.Single().Text);
    }

    [Theory]
    [MemberData(nameof(TabKeys))]
    public void Each_guide_covers_purpose_what_you_need_steps_a_good_result_and_where_the_result_goes(string key)
    {
        var guide = StudioGuide.For(key, key);
        var headings = guide.Blocks.OfType<GuideHeading>().Select(h => h.Text).ToList();
        // In this order, each with text under it.
        Assert.Equal(StudioGuide.RequiredHeadings, headings.Where(StudioGuide.RequiredHeadings.Contains));
        foreach (var heading in StudioGuide.RequiredHeadings)
        {
            var at = guide.Blocks.ToList().FindIndex(b => b is GuideHeading && b.Text == heading);
            Assert.True(at + 1 < guide.Blocks.Count && guide.Blocks[at + 1] is not GuideHeading, $"{key}: \"{heading}\" has nothing under it");
        }
        // Numbered steps, 1 to n, under Steps.
        var steps = guide.Blocks.OfType<GuideStep>().Select(s => s.Number).ToList();
        Assert.True(steps.Count >= 3, key);
        Assert.Equal(Enumerable.Range(1, steps.Count), steps);
        // The result goes to staging; files reach VaM only through the pending changes list.
        var where = Section(guide, "Where the result goes");
        Assert.Contains("staging folder", where);
        Assert.Contains("Pending", where);
        Assert.Contains("Open folder", where);
        // Plain words: no backlog ids or job type names.
        var text = string.Join("\n", guide.Blocks.Select(b => b.Text));
        Assert.DoesNotMatch(@"\b[A-Z]\d+-\d+\b", text);
        Assert.DoesNotContain("job.json", text);
    }

    /// <summary>
    /// Every bold label in a guide is a label the screen shows: a string in the Texture Studio's XAML or view
    /// models (or Pending and Apply, from the sidebar and the Pending screen).
    /// </summary>
    [Theory]
    [MemberData(nameof(TabKeys))]
    public void Bold_labels_in_a_guide_are_the_screens_own_labels(string key)
    {
        var src = Path.Combine(RepoRoot(), "src", "VarManager.App");
        var files = Directory.EnumerateFiles(Path.Combine(src, "TextureStudio"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Append(Path.Combine(src, "TextureSets", "TextureSetPickerViewModel.cs"))
            .Append(Path.Combine(src, "Sections", "PendingSectionViewModel.cs"))
            .Append(Path.Combine(src, "Shell", "HeaderActions.xaml"));
        var quoted = files.SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"([^\"\\r\\n]*)\"").Select(m => m.Groups[1].Value))
            .Select(s => s.Replace("&#x2026;", "…").Replace("&amp;", "&"))
            .ToList();
        var guide = StudioGuide.For(key, key);
        Assert.NotEmpty(guide.BoldLabels);
        foreach (var label in guide.BoldLabels.Distinct())
            Assert.True(quoted.Any(q => q == label || q.StartsWith(label, StringComparison.Ordinal) && !char.IsLetter(q[label.Length])),
                $"{key}: **{label}** is not a label on the screen");
    }

    [Fact]
    public void The_guide_text_reads_headings_steps_bullets_paragraphs_and_bold_labels()
    {
        var guide = StudioGuide.Parse("x", "# Title\n\n## What\nOne line\nand the next.\n\n- A **Look** here\n1. Press **Run**.\n2. Wait.\nAn **unclosed mark", "Fallback");
        Assert.Equal("Title", guide.Title);
        Assert.Collection(guide.Blocks,
            b => Assert.Equal("What", Assert.IsType<GuideHeading>(b).Text),
            b => Assert.Equal("One line and the next.", Assert.IsType<GuideParagraph>(b).Text),
            b => Assert.Equal([new GuideSpan("A ", false), new GuideSpan("Look", true), new GuideSpan(" here", false)], Assert.IsType<GuideBullet>(b).Spans),
            b => Assert.Equal((1, "Press Run."), (Assert.IsType<GuideStep>(b).Number, b.Text)),
            b => Assert.Equal("2.", Assert.IsType<GuideStep>(b).NumberText),
            b => Assert.Equal("An **unclosed mark", Assert.IsType<GuideParagraph>(b).Text));
        Assert.Equal(["Look", "Run"], guide.BoldLabels);
        Assert.Equal("Fallback", StudioGuide.Parse("x", "text", "Fallback").Title);
    }

    private static string Section(StudioGuide guide, string heading) =>
        string.Join("\n", guide.Blocks.SkipWhile(b => !(b is GuideHeading && b.Text == heading)).Skip(1).TakeWhile(b => b is not GuideHeading).Select(b => b.Text));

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
