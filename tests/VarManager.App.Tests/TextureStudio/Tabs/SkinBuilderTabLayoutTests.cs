using System.Windows;
using System.Windows.Controls;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.TextureStudio.Tabs;
using VarManager.App.Tests.TextureStudio.Layout;
using VarManager.Core.Shared;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;

namespace VarManager.App.Tests.TextureStudio.Tabs;

/// <summary>
/// U3-3: the Skin Builder on the page of the other tabs: the slots, the sliders and the character feed the preview, the part strip
/// and the bottom bar say what is filled, the sent maps stay in reach of a drag at every size, and the states (empty, missing file,
/// wrong UV set, no figure) say so in plain words.
/// </summary>
public class SkinBuilderTabLayoutTests
{
    private static readonly IReadOnlyList<CharacterUvSet> Characters =
    [
        new CharacterUvSet { Character = "Example A", UvSet = "UV: Base Female", Gender = "female" },
        new CharacterUvSet { Character = "Example B", UvSet = "UV: Base Female", Gender = "female" },
        new CharacterUvSet { Character = "Example C", UvSet = "UV: Olympia", Gender = "female" },
    ];

    private sealed class Arrangement : IDisposable
    {
        public StudioFixture Fixture { get; } = new(size: 128, characters: () => Characters);

        public List<string> Opened { get; } = [];

        public SkinPreviewViewModel Preview { get; }

        public SkinBuilderViewModel Tab => Fixture.Studio.SkinBuilder;

        public SkinBuilderPage Page => Tab.Page;

        public Arrangement(bool figure = true)
        {
            Fixture.Studio.SelectedPage = Tab;
            Preview = new SkinPreviewViewModel(_ => figure ? SkinPreviewViewModelTests.Sphere() : throw new InvalidOperationException("no figure"), url =>
            {
                lock (Opened)
                    Opened.Add(url);
                return File.OpenRead(url);
            });
            Tab.UsePage(new SkinBuilderPage(Tab, Fixture.Studio, TimeSpan.Zero, Preview));
        }

        public void SendSet() => Tab.AddFolder(SkinBuilderTrayTests.SetFolder(Fixture.Combine("vmtex", "set")));

        public void FillFromSet() => Tab.Groups[0].FillGridCommand.Execute(null);

        public SkinSlotViewModel Slot(SkinRegion region, SkinMap map) => Tab.Grid.Slots.Single(s => s.Region == region && s.Map == map);

        public void Dispose() => Fixture.Dispose();
    }

    /// <summary>Waits until the preview has drawn at least once and has nothing more to draw (a render starts a moment after the maps are read).</summary>
    private static async Task Rendered(SkinPreviewViewModel preview, bool expectImage = true)
    {
        for (var i = 0; i < 1200; i++)
        {
            await preview.Idle;
            if (!expectImage || preview.Image is not null || preview.Status is not null)
            {
                await preview.Idle;
                return;
            }
            await Task.Delay(25);
        }
        throw new TimeoutException("The preview didn't draw.");
    }

    [Fact]
    public void Empty_says_what_to_do_and_has_no_main_button()
    {
        using var a = new Arrangement();
        var page = a.Page;
        Assert.False(page.ActionBar.HasPrimary);
        Assert.Equal("Nothing in the slots yet", page.ActionBar.StatusText);
        Assert.Contains("Fill grid", page.ActionBar.DetailText);
        Assert.False(page.Picture.ShowsContent);
        Assert.Equal("Nothing to preview yet", page.Picture.MessageTitle);
        Assert.Contains("Fill the slots", page.Picture.MessageText);
        Assert.All(page.Parts.Parts, p => Assert.Equal("empty", p.Status));
        Assert.Empty(a.Opened);
    }

    [Fact]
    public async Task Filling_the_slots_feeds_the_preview_and_the_parts_and_the_bar_say_what_is_filled()
    {
        using var a = new Arrangement();
        a.SendSet();
        a.FillFromSet();
        await Rendered(a.Preview);

        var page = a.Page;
        Assert.Equal(4, a.Page.Feed.Slots.Count);
        Assert.NotNull(a.Preview.Image);
        Assert.True(page.Picture.ShowsContent);
        Assert.Equal("2 of 6 maps", page.Parts.Parts.Single(p => p.Id == "face").Status);
        Assert.Equal("1 of 6 maps", page.Parts.Parts.Single(p => p.Id == "torso").Status);
        Assert.Equal("empty", page.Parts.Parts.Single(p => p.Id == "genitals").Status);
        Assert.StartsWith("4 of 24 maps", page.ActionBar.StatusText);
        Assert.Contains("Nothing yet for the genitals", page.ActionBar.DetailText);
        Assert.False(page.ActionBar.IsBlocked);
    }

    [Fact]
    public async Task A_slider_only_shades_again_and_the_maps_are_not_read_again()
    {
        using var a = new Arrangement();
        a.SendSet();
        a.FillFromSet();
        await Rendered(a.Preview);
        var reads = a.Opened.Count;
        Assert.Equal(4, reads);

        a.Tab.Grid.Sliders.Numbers.Single(n => n.Field == SkinPreset.Gloss).Text = "9";
        await Rendered(a.Preview);

        Assert.Equal(9, a.Preview.Shading.Gloss);
        Assert.Equal(reads, a.Opened.Count);
    }

    [Fact]
    public async Task Another_map_in_a_slot_changes_the_maps_the_preview_shows()
    {
        using var a = new Arrangement();
        a.SendSet();
        a.FillFromSet();
        await Rendered(a.Preview);
        a.Slot(SkinRegion.Face, SkinMap.Normal).ClearCommand.Execute(null);
        await Rendered(a.Preview);

        Assert.Equal(3, a.Page.Feed.Slots.Count);
        Assert.DoesNotContain((SkinRegion.Face, SkinMap.Normal), a.Page.Feed.Slots.Keys);
        Assert.Equal("1 of 6 maps", a.Page.Parts.Parts.Single(p => p.Id == "face").Status);
    }

    [Fact]
    public void The_character_is_named_in_the_bar_and_a_change_reaches_the_feed()
    {
        using var a = new Arrangement();
        a.SendSet();
        a.FillFromSet();
        var applied = 0;
        a.Page.Feed.Applied += (_, _) => applied++;
        a.Tab.Grid.UseCharacterCommand.Execute("Example B");
        Assert.True(applied > 0);
        Assert.Equal("4 of 24 maps, for Example B", a.Page.ActionBar.StatusText);
    }

    [Fact]
    public async Task Picking_a_part_frames_it()
    {
        using var a = new Arrangement();
        a.SendSet();
        a.FillFromSet();
        await Rendered(a.Preview);
        await Rendered(a.Preview);
        var face = a.Preview.Camera;
        a.Page.Parts.Select("torso");
        Assert.NotSame(face, a.Preview.Camera);
        Assert.Equal(1, a.Preview.Magnification);
        a.Preview.Zoom(0.5);
        Assert.Equal(2, a.Preview.Magnification);
        Assert.Equal(2, a.Page.Picture.Zoom);
    }

    [Fact]
    public async Task A_file_that_is_gone_is_left_out_of_the_preview_and_named_in_the_bar()
    {
        using var a = new Arrangement();
        a.SendSet();
        a.FillFromSet();
        await Rendered(a.Preview);
        File.Delete(a.Slot(SkinRegion.Torso, SkinMap.Diffuse).Entry!.Path);
        a.Tab.Refresh();
        await Rendered(a.Preview);

        Assert.True(a.Slot(SkinRegion.Torso, SkinMap.Diffuse).IsMissing);
        Assert.DoesNotContain((SkinRegion.Torso, SkinMap.Diffuse), a.Page.Feed.Slots.Keys);
        Assert.True(a.Page.ActionBar.IsBlocked);
        Assert.Contains("The file is gone for Torso Diffuse", a.Page.ActionBar.DetailText);
        Assert.NotNull(a.Preview.Image);
    }

    [Fact]
    public void Maps_and_a_character_of_another_UV_set_say_so_on_the_bar_and_the_picture()
    {
        using var a = new Arrangement();
        var own = Directory.CreateDirectory(a.Fixture.Combine("own")).FullName;
        var map = Path.Combine(own, "torso_D.png");
        File.WriteAllBytes(map, SkinBuilderTrayTests.Png());
        a.Tab.Send(new SkinTrayGathered(SkinTrayTools.Cleanup, "Example look", own, false, [new SkinTrayItem { Path = map, Kind = "torso-diffuse" }]), character: "Example C");
        a.Tab.Grid.UseCharacterCommand.Execute("Example C");
        a.Slot(SkinRegion.Torso, SkinMap.Diffuse).ClearCommand.Execute(null);
        a.SendSet();

        Assert.True(a.Tab.Grid.HasUvProblem);
        Assert.True(a.Page.ActionBar.IsBlocked);
        Assert.Contains("UV set", a.Page.ActionBar.DetailText);
        Assert.Contains("may not line up", a.Page.Picture.NoteText);
    }

    [Fact]
    public async Task Without_the_figure_the_picture_says_so_and_the_slots_still_work()
    {
        using var a = new Arrangement(figure: false);
        a.SendSet();
        a.FillFromSet();
        await Rendered(a.Preview);

        Assert.False(a.Page.Picture.ShowsContent);
        Assert.Contains("needs the G2F figure", a.Page.Picture.MessageText);
        Assert.Equal(4, a.Tab.Grid.Model.Filled.Count);
        Assert.StartsWith("4 of 24 maps", a.Page.ActionBar.StatusText);
    }

    [Fact]
    public void More_maps_opens_by_itself_when_a_detail_or_decal_slot_is_filled()
    {
        using var a = new Arrangement();
        var grid = a.Tab.Grid;
        Assert.False(grid.ShowsMoreMaps);
        Assert.All(grid.Rows, r => Assert.Equal(4, r.Shown.Count));
        Assert.Equal(["Diffuse", "Specular", "Gloss", "Normal"], grid.Headings.Select(h => h.Text));
        grid.ShowsMoreMaps = true;
        Assert.All(grid.Rows, r => Assert.Equal(6, r.Shown.Count));
        grid.ShowsMoreMaps = false;

        var merge = Directory.CreateDirectory(a.Fixture.Combine("vmtex", "merge")).FullName;
        File.WriteAllBytes(Path.Combine(merge, "lips_and_mu_face_detail_0000f1.png"), SkinBuilderTrayTests.Png(0.75f, 0.25f, 0.35f));
        File.WriteAllText(Path.Combine(merge, "lips_and_mu_merge_0000f3.json"), """{ "kind": "faceDetail", "output": "lips_and_mu_face_detail_0000f1.png" }""");
        File.WriteAllText(Path.Combine(merge, "job_0000f4.json"), """{ "type": "merge-layers", "parameters": { "name": "lips_and_mu" } }""");
        a.Tab.AddFolder(merge);
        a.Tab.Groups[0].FillGridCommand.Execute(null);
        Assert.False(a.Slot(SkinRegion.Face, SkinMap.Detail).IsEmpty);
        Assert.All(grid.Rows, r => Assert.Equal(6, r.Shown.Count));
        Assert.True(grid.HasMoreFilled);
        Assert.False(grid.CanCloseMoreMaps);
    }

    [Fact]
    public void The_tray_opens_by_itself_when_maps_arrive_and_every_card_keeps_its_buttons()
    {
        using var a = new Arrangement();
        var sections = a.Page.Sections;
        Assert.Equal("empty", sections.TraySummary);
        a.SendSet();
        Assert.True(sections.TrayOpen);
        Assert.Contains("map", sections.TraySummary);
        Assert.NotNull(a.Tab.Groups[0].FillGridCommand);
        Assert.NotNull(a.Tab.Groups[0].OpenFolderCommand);
        Assert.NotNull(a.Tab.Groups[0].RemoveCommand);
        Assert.NotNull(a.Tab.AddFolderCommand);
        Assert.NotNull(a.Tab.RemoveMissingCommand);
    }

    [Theory]
    [InlineData(10, 400, 0)]
    [InlineData(100, 400, 0)]
    [InlineData(2, 400, -18)]
    [InlineData(395, 400, 17)]
    [InlineData(200, 80, 0)]
    public void Dragging_near_the_edge_of_the_column_scrolls_it(double y, double height, double expected)
    {
        var step = SkinTrayDrag.ScrollStep(y, height);
        if (y == 10)
            Assert.True(step < 0);
        else
            Assert.Equal(expected, step);
    }

    public static TheoryData<double, double, bool> Sizes => new() { { 1600, 1000, false }, { 1100, 800, false }, { 900, 560, false }, { 1100, 800, true } };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void The_slots_the_preview_and_the_tray_are_all_reachable_at_every_size_with_no_binding_errors(double width, double height, bool details) => StudioStage.OnSta(() =>
    {
        using var a = new Arrangement();
        a.SendSet();
        a.FillFromSet();
        StudioStage.Pump(Rendered(a.Preview));
        using var host = new TabHost(a.Fixture);
        host.ShowDetails(details);
        host.Layout(width, height);
        StudioStage.Pump(a.Preview.Idle);
        host.Layout(width, height);

        var elements = StudioStage.Find<FrameworkElement>(host.Root).ToList();
        // The preview is in the picture area, drawn, and large enough to see.
        var view = elements.OfType<SkinPreviewView>().Single();
        Assert.True(StudioStage.IsShown(view));
        Assert.True(view.ActualWidth >= 200 && view.ActualHeight >= 150, $"preview {view.ActualWidth}x{view.ActualHeight}");
        // Every slot is there, takes drops and is shown (in the scrolling settings column).
        var slots = elements.OfType<Button>().Where(b => b.DataContext is SkinSlotViewModel).ToList();
        Assert.Equal(16, slots.Count);
        Assert.All(slots, s => Assert.True(s.AllowDrop));
        // A tray card can be reached by scrolling the column, and dragged from there.
        var card = elements.First(e => SkinTrayDrag.GetItem(e) is not null);
        card.BringIntoView();
        host.Layout(width, height);
        Assert.NotNull(SkinTrayDrag.GetItem(card));
        Assert.Contains(host.Frame!.Template.FindName("SettingsSide", host.Frame) as ScrollViewer, Ancestors(card).OfType<ScrollViewer>());
        // The bar is pinned and has no dead button.
        Assert.DoesNotContain(elements.OfType<Button>(), b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Skin Builder" && b.IsVisible);
        Assert.Empty(host.BindingErrors);
    });

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject node)
    {
        for (var parent = System.Windows.Media.VisualTreeHelper.GetParent(node); parent is not null; parent = System.Windows.Media.VisualTreeHelper.GetParent(parent))
            yield return parent;
    }

    [Fact]
    public void An_empty_Skin_Builder_has_no_binding_errors_and_shows_the_message_in_the_picture() => StudioStage.OnSta(() =>
    {
        using var a = new Arrangement();
        using var host = new TabHost(a.Fixture);
        host.Layout(1100, 800);
        Assert.Empty(host.BindingErrors);
        Assert.Contains(StudioStage.Find<TextBlock>(host.Root), t => t.Text == "Nothing to preview yet" && StudioStage.IsShown(t));
    });
}
