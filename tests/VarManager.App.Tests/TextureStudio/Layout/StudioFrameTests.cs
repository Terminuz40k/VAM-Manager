using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.TextureSets;

namespace VarManager.App.Tests.TextureStudio.Layout;

/// <summary>U3-1: the page frame laid out, offscreen, at the room the app's window gives a tab.</summary>
[Collection(LargeImages.Name)]
public class StudioFrameTests
{
    [Theory]
    [InlineData(1330, 800, 344, false, false, false, false)]
    [InlineData(884, 800, 344, false, true, false, false)]
    [InlineData(830, 600, 290, false, true, true, false)]
    [InlineData(687, 700, 264, false, true, false, false)]
    [InlineData(505, 700, 264, true, true, true, false)]
    [InlineData(505, 400, 264, true, true, true, true)]
    public void The_size_rule(double width, double height, double settings, bool stacked, bool narrow, bool isShort, bool low) =>
        Assert.Equal(new StudioFrameShape(stacked, narrow, isShort, low, settings), StudioFrameLayout.For(width, height));

    [Fact]
    public void Part_chips_that_dont_fit_are_cut_widest_first()
    {
        Assert.Equal([50, 60, 70], StudioPartsPanel.Share([50, 60, 70], 200));
        Assert.Equal([50, 75, 75], StudioPartsPanel.Share([50, 100, 120], 200));
    }

    public static TheoryData<double, double, bool> Windows => new()
    {
        { 1600, 1000, false },
        { 1600, 1000, true },
        { 1600 / 1.5, 1000 / 1.5, false },
        { 1280, 800, true },
        { 1100, 800, false },
        { 1100, 800, true },
        { 900, 560, false },
        { 1100, 560, true },
        { 900, 560, true },
    };

    /// <summary>Nothing is cut off at the sides, the bottom bar is at the bottom, and the picture can be seen.</summary>
    [Theory]
    [MemberData(nameof(Windows))]
    public void Every_part_is_inside_the_page(double width, double height, bool details) => StudioStage.OnSta(() =>
    {
        // Body swap after a run, Cleanup with its spots, and Cleanup after a run: four buttons in the bottom bar.
        foreach (var page in new[] { 0, 1, 2 })
        {
            var cleanup = page > 0;
            using var stage = new StudioStage(20);
            if (!cleanup)
                stage.SwapDone();
            var frame = cleanup ? stage.CleanupFrame(true, after: page == 2) : stage.SwapFrame();
            var root = StudioStage.Window(frame, cleanup ? 1 : 0, withShell: true, details);
            stage.Layout(root, width, height);

            var left = StudioStage.Sidebar;
            var right = width - (details ? StudioStage.DetailsPane : 0);
            foreach (var control in StudioStage.Find<Control>(frame).Where(c => c is ButtonBase or ListBoxItem or Slider && StudioStage.IsShown(c)))
            {
                var at = At(control, root);
                Assert.True(at.Left >= left && at.Right <= right + 0.5, $"{control} {control.DataContext} at {at}");
            }

            var bar = StudioStage.Find<StudioActionBar>(frame).Single();
            Assert.Equal(height - 28, At(bar, root).Bottom, 0);
            foreach (var button in StudioStage.Find<Button>(bar).Where(StudioStage.IsShown))
                Assert.True(At(button, root).Bottom <= height - 28);

            var picture = cleanup ? (FrameworkElement)StudioStage.Find<TileView>(frame).Single() : StudioStage.Find<PreviewView>(frame).Single();
            // At 900 x 560 with the details pane the column is 307 px wide: there the picture shows after a turn of the wheel.
            if (right - left < 400)
            {
                StudioStage.Find<StudioScrollViewer>(frame).First().ScrollToVerticalOffset(160);
                stage.Layout(root, width, height);
            }
            var seen = Rect.Intersect(At(picture, root), new Rect(left, 0, right - left, At(bar, root).Top));
            Assert.True(seen is { Width: >= 270, Height: >= 110 }, $"picture {seen} page {page}");
        }
    });

    [Fact]
    public void In_one_column_the_picture_comes_before_the_settings() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(5);
        stage.SwapReady();
        var frame = stage.SwapFrame();
        var root = StudioStage.Window(frame, 0, withShell: true, details: true);
        stage.Layout(root, 1100, 800);
        Assert.True(StudioFrame.GetIsStacked(frame));
        Assert.True(At(StudioStage.Find<PreviewView>(frame).Single(), root).Bottom <= At(StudioStage.Find<CheckBox>(frame).First(), root).Top);
        stage.Layout(root, 1600, 1000);
        Assert.False(StudioFrame.GetIsStacked(frame));
        Assert.True(At(StudioStage.Find<PreviewView>(frame).Single(), root).Left > At(StudioStage.Find<CheckBox>(frame).First(), root).Right);
    });

    [Fact]
    public void The_picker_covers_the_settings_and_makes_only_the_rows_in_sight() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(900);
        stage.SwapReady();
        var frame = stage.SwapFrame();
        var root = StudioStage.Window(frame, 0, withShell: true);
        stage.Layout(root, 1600, 1000);
        Assert.Empty(StudioStage.Find<StudioPickerPanel>(frame));

        stage.FaceCard.IsPicking = true;
        stage.Layout(root, 1600, 1000);
        var panel = StudioStage.Find<StudioPickerPanel>(frame).Single();
        Assert.Equal(StudioFrameLayout.SettingsFull, panel.ActualWidth, 0);
        Assert.DoesNotContain(StudioStage.Find<Slider>(frame), StudioStage.IsShown);
        Assert.InRange(StudioStage.Find<ListBoxItem>(panel).Count(), 5, 60);

        // Narrower: the rows follow, so the star stays in sight.
        stage.Layout(root, 1100, 800);
        var list = StudioStage.Find<StudioPickerList>(panel).Single();
        Assert.All(StudioStage.Find<ListBoxItem>(panel), r => Assert.True(At(r, root).Right <= At(list, root).Right + 6.5));

        stage.FaceCard.Picker!.CloseCommand.Execute(null);
        stage.Layout(root, 1100, 800);
        Assert.Empty(StudioStage.Find<StudioPickerPanel>(frame));
        Assert.Contains(StudioStage.Find<Slider>(frame), StudioStage.IsShown);
    });

    [Fact]
    public void Escape_closes_the_picker_and_enter_picks_the_row() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(12);
        stage.PickBoth();
        stage.FaceCard.IsPicking = true;
        var frame = stage.SwapFrame();
        var root = StudioStage.Window(frame, 0, withShell: true);
        // A message-only window: key events need one, and it is never on screen.
        using var source = new HwndSource(new HwndSourceParameters("U3-1 test") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 1600, Height = 1000 }) { RootVisual = root };
        stage.Layout(root, 1600, 1000);
        Press(StudioStage.Find<TextBox>(frame).Single(), Key.Escape);
        Assert.False(stage.FaceCard.IsPicking);
        Assert.Equal("Example look", stage.FaceCard.Name);

        stage.FaceCard.IsPicking = true;
        stage.Layout(root, 1600, 1000);
        var list = StudioStage.Find<StudioPickerList>(frame).Single();
        list.SelectedIndex = 4;
        Assert.Equal("Example look", stage.FaceCard.Name);
        var row = (StudioLookRow)list.SelectedItem;
        var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(4);
        item.Focus();
        Press(item, Key.Enter);
        Assert.Equal(row.Item.Label, stage.FaceCard.Name);
        Assert.False(stage.FaceCard.IsPicking);

        void Press(UIElement on, Key key)
        {
            var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            on.RaiseEvent(down);
            if (!down.Handled)
                on.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        }
    });

    [Fact]
    public void The_neutral_controls_stay_inside_the_frame() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        var frame = stage.SwapFrame();
        var root = (Grid)StudioStage.Window(frame, 0, withShell: true);
        var outside = new CheckBox();
        root.Children.Add(outside);
        stage.Layout(root, 1600, 1000);
        var neutral = root.FindResource("StudioCheckBox");
        Assert.NotSame(((Style)neutral).Setters.OfType<Setter>().First(s => s.Property == Control.TemplateProperty).Value, outside.Template);
        Assert.All(StudioStage.Find<CheckBox>(frame), c => Assert.Same(((Style)neutral).Setters.OfType<Setter>().First(s => s.Property == Control.TemplateProperty).Value, c.Template));
    });

    [Fact]
    public void Taking_the_choices_off_the_screen_keeps_what_is_chosen() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        var choices = StudioStage.Group(new("a", "The body"), new("b", "The face"));
        var list = new StudioChoiceList { ItemsSource = choices };
        list.SetResourceReference(FrameworkElement.StyleProperty, "StudioSegments");
        var host = new Grid { Children = { list } };
        host.Resources = StudioStage.Resources(withShell: true);
        stage.Layout(host, 300, 60);
        Assert.Equal(0, list.SelectedIndex);
        list.SelectedIndex = 1;
        Assert.Equal("b", choices.Single(c => c.IsSelected).Id);
        choices[0].IsSelected = true;
        StudioStage.Pump();
        Assert.Equal(0, list.SelectedIndex);

        list.SelectedIndex = -1;
        Assert.Equal("a", choices.Single(c => c.IsSelected).Id);
        list.ItemsSource = null;
        Assert.Equal("a", choices.Single(c => c.IsSelected).Id);
    });

    [Fact]
    public void Parts_choices_and_buttons_have_names_for_a_screen_reader() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        stage.SwapParts[TextureSlots.Genitals].Block("not in this body");
        var frame = stage.SwapFrame();
        var root = StudioStage.Window(frame, 0, withShell: true);
        stage.Layout(root, 1600, 1000);
        var spoken = StudioStage.Find<Control>(frame).Where(c => c is ButtonBase or ListBoxItem or Slider or StudioChoiceList && StudioStage.IsShown(c) && c is { Focusable: true } and not RepeatButton)
            .Select(c => (Control: c, Name: System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(c)?.GetName())).ToList();
        Assert.All(spoken, s => Assert.False(string.IsNullOrWhiteSpace(s.Name) || s.Name.Contains("VarManager"), $"{s.Control} {s.Control.DataContext}: '{s.Name}'"));
        Assert.Contains(spoken, s => s.Name == "Genitals, not in this body");
        Assert.Contains(spoken, s => s is { Control: Slider } && s.Name!.StartsWith("Strength"));
    });

    private static Rect At(FrameworkElement element, FrameworkElement root) =>
        element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
}
