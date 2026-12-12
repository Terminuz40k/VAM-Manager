using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.SkinBuilder;
using VarManager.Core.TextureSets;

namespace VarManager.App.Tests.TextureStudio.Layout;

/// <summary>U3-1: what the review asked of the page itself: where the focus goes, the wheel and the keys over the picture, long lists, the one column.</summary>
[Collection(LargeImages.Name)]
public class StudioFrameReviewTests
{
    private static readonly RelayCommand Nothing = new(() => { });

    /// <summary>A page in a message-only window: the focus and the keys need one, and it is never on screen.</summary>
    private sealed class Page : IDisposable
    {
        private readonly HwndSource _source;
        private readonly double _width, _height;
        private readonly StudioStage _stage;

        public Page(StudioStage stage, StudioFrame frame, double width = 1600, double height = 1000, bool details = false)
        {
            (_stage, Frame, _width, _height) = (stage, frame, width, height);
            Root = StudioStage.Window(frame, 0, withShell: true, details);
            _source = new HwndSource(new HwndSourceParameters("U3-1 test") { ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = (int)width, Height = (int)height }) { RootVisual = Root };
            Layout();
        }

        public StudioFrame Frame { get; }

        public FrameworkElement Root { get; }

        public void Layout() => _stage.Layout(Root, _width, _height);

        public T One<T>(Func<T, bool>? which = null) where T : DependencyObject => StudioStage.Find<T>(Frame).First(which ?? (_ => true));

        public Button Button(string label) => One<Button>(b => StudioStage.IsShown(b) && (System.Windows.Automation.AutomationProperties.GetName(b) == label || b.Content as string == label));

        public void Press(UIElement on, Key key)
        {
            var down = new KeyEventArgs(Keyboard.PrimaryDevice, _source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            on.RaiseEvent(down);
            if (!down.Handled)
                on.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, _source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        }

        /// <summary>One turn of the wheel, as Windows' message becomes it: the preview event, then the event itself unless that was handled.</summary>
        public void Wheel(UIElement over, int delta)
        {
            var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            over.RaiseEvent(preview);
            if (!preview.Handled)
                over.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = Mouse.MouseWheelEvent });
            Layout();
        }

        public void Dispose() => _source.Dispose();
    }

    // ------------------------------ 2, 12: the focus ------------------------------

    [Fact]
    public void Closing_the_picker_gives_the_focus_back_to_change() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(12);
        stage.PickBoth();
        using var page = new Page(stage, stage.SwapFrame());
        var ways = new Dictionary<string, Action>
        {
            ["Escape"] = () => page.Press(page.One<TextBox>(), Key.Escape),
            ["Close"] = () => stage.FaceCard.Picker!.CloseCommand.Execute(null),
            ["a look"] = () => stage.FaceCard.Picker!.ChooseCommand.Execute(stage.FaceCard.Picker.Rows[3]),
        };
        foreach (var (way, close) in ways)
        {
            stage.FaceCard.IsPicking = true;
            page.Layout();
            Assert.True(page.One<TextBox>().IsKeyboardFocused, way);
            close();
            page.Layout();
            Assert.Same(page.Button(stage.FaceCard.ChangeName), Keyboard.FocusedElement);
        }

        // A run starts with the picker open: Change is off, and gets the focus when it is on again.
        stage.FaceCard.IsPicking = true;
        page.Layout();
        stage.FaceCard.IsLocked = true;
        page.Layout();
        Assert.False(page.Button(stage.FaceCard.ChangeName).IsKeyboardFocused);
        stage.FaceCard.IsLocked = false;
        page.Layout();
        Assert.True(page.Button(stage.FaceCard.ChangeName).IsKeyboardFocused);

        // The other card's picker opens instead: its search box keeps the focus.
        stage.FaceCard.IsPicking = true;
        page.Layout();
        stage.BodyCard.IsPicking = true;
        page.Layout();
        Assert.True(page.One<TextBox>().IsKeyboardFocused);
        Assert.Equal("Choose a body", page.One<StudioPickerPanel>().DataContext is StudioLookPickerViewModel p ? p.Title : null);
    });

    [Fact]
    public void After_cancel_from_the_keyboard_the_main_button_has_the_focus() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        var canCancel = true;
        var bar = new StudioActionBarViewModel(new StudioAction("Swap the body", Nothing), new RelayCommand(() => { }, () => canCancel));
        var frame = stage.SwapFrame();
        frame.ActionBar = bar;
        using var page = new Page(stage, frame);
        page.Button("Swap the body").Focus();
        bar.ShowRunning("Part 1", 0.2);
        page.Layout();
        Assert.True(page.Button("Cancel").IsKeyboardFocused);

        // Pressed: the command goes off at once, and the button with it. The run stops some time later.
        canCancel = false;
        bar.ShowCancelling();
        RelayCommand.RaiseCanExecuteChanged();
        page.Layout();
        Assert.False(page.Button("Cancel").IsEnabled);
        bar.ShowCancelled();
        page.Layout();
        Assert.True(page.Button("Swap the body").IsKeyboardFocused);

        // Someone who went elsewhere meanwhile stays there.
        canCancel = true;
        bar.ShowRunning("Part 1", 0.2);
        page.Layout();
        var slider = page.One<Slider>();
        slider.Focus();
        bar.ShowDone("Done.");
        page.Layout();
        Assert.True(slider.IsKeyboardFocused);
    });

    // ------------------------------ 4: one column ------------------------------

    [Fact]
    public void In_one_column_the_page_gets_shorter_again_when_a_section_closes() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        var frame = stage.SwapFrame();
        var fold = ((StackPanel)frame.Sections!).Children.OfType<StudioFold>().First();
        fold.Content = new Border { Height = 500 };
        using var page = new Page(stage, frame, 1100, 800, details: true);
        Assert.True(StudioFrame.GetIsStacked(frame));
        var scroll = page.One<StudioScrollViewer>();
        var closed = scroll.ExtentHeight;
        fold.IsExpanded = true;
        page.Layout();
        Assert.True(scroll.ExtentHeight > closed + 400);
        fold.IsExpanded = false;
        page.Layout();
        Assert.Equal(closed, scroll.ExtentHeight, 1);
    });

    // ------------------------------ 11: the bottom bar ------------------------------

    [Fact]
    public void A_long_status_is_cut_off_and_whole_in_the_tooltip() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        using var page = new Page(stage, stage.SwapFrame(), 1100, 560, details: true);
        var bar = page.One<StudioActionBar>();
        stage.SwapBar.ShowFailed("Short.");
        page.Layout();
        var before = bar.ActualHeight;
        var why = string.Join(" ", Enumerable.Repeat("A very long explanation of what went wrong with this picture.", 20));
        stage.SwapBar.ShowFailed(why, string.Join(" ", Enumerable.Repeat("That didn't work.", 20)));
        page.Layout();
        Assert.InRange(bar.ActualHeight, before, before + 60);
        Assert.Contains(StudioStage.Find<FrameworkElement>(bar), e => e.ToolTip is string tip && tip.Contains(why));
    });

    // ------------------------------ 13: the results ------------------------------

    [Fact]
    public void Thousands_of_results_open_at_once_and_only_those_in_sight_are_read() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        var files = Enumerable.Range(0, 300).SelectMany(i => SkinTrayKinds.TileMapTypes.Select(m => new StudioResultFile($@"X:\none\{i}_{m}.png", $"Skin {i}", SkinTrayKinds.Tile(TextureSlots.Torso, m))))
            .Concat(Enumerable.Range(0, 300).Select(i => new StudioResultFile($@"X:\none\report_{i}.json", "", null))).ToList();
        stage.Results.Show(files);
        using var page = new Page(stage, stage.SwapFrame());
        var clock = Stopwatch.StartNew();
        stage.SwapPicture.ShowView(StudioPreviewPicture.ResultsView);
        page.Layout();
        clock.Stop();
        var list = page.One<StudioResultsList>();
        Assert.InRange(Tiles().Count, 8, 120);
        // The pictures come on the thread pool, two at a time.
        var waited = Stopwatch.StartNew();
        while (Read() < 8 && waited.Elapsed < TimeSpan.FromSeconds(10))
            StudioStage.Pump(Task.Delay(20));
        StudioStage.Pump(Task.Delay(200));
        Assert.InRange(Read(), 8, 120);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(clock.ElapsedMilliseconds < 400, $"{clock.ElapsedMilliseconds} ms");

        // The wheel and the "Other files" at the end.
        var scroll = StudioStage.Find<StudioScrollViewer>(list).Single();
        Assert.True(scroll.ScrollableHeight > 10_000);
        scroll.ScrollToEnd();
        page.Layout();
        var fold = StudioStage.Find<StudioFold>(list).Single();
        Assert.Equal("300", fold.Summary);
        fold.IsExpanded = true;
        page.Layout();
        Assert.True(stage.Results.IsOtherOpen);
        Assert.InRange(StudioStage.Find<Button>(list).Count(), 1, 160);
        scroll.ScrollToEnd();
        page.Layout();
        Assert.Contains(StudioStage.Find<Button>(list), b => b.DataContext is StudioResultItem { FileName: "report_299.json" });
        fold = StudioStage.Find<StudioFold>(list).FirstOrDefault();
        stage.Results.IsOtherOpen = false;
        page.Layout();
        Assert.DoesNotContain(StudioStage.Find<Button>(list), b => b.DataContext is StudioResultItem { FileName: "report_299.json" });

        // A run that made no maps says so.
        stage.Results.Show([new StudioResultFile(@"X:\none\report.json", "", null)]);
        page.Layout();
        Assert.Contains(StudioStage.Find<TextBlock>(list), t => t.Text.StartsWith("This run made no finished maps"));

        int Read() => stage.Results.Groups.SelectMany(g => g.Items).Count(i => i.Thumbnail!.IsLoaded);
        List<Button> Tiles() => [.. StudioStage.Find<Button>(list).Where(b => b.DataContext is StudioResultItem)];
    });

    // ------------------------------ 13: the wheel, the keys, the second click ------------------------------

    [Fact]
    public void In_one_column_the_wheel_over_the_picture_scrolls_the_page() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapDone();
        var frame = stage.SwapFrame();
        using (var page = new Page(stage, frame, 1100, 800, details: true))
        {
            var scroll = page.One<StudioScrollViewer>();
            page.Wheel(page.One<PreviewView>(), -120);
            Assert.True(scroll.VerticalOffset > 0);
            Assert.Equal(1, stage.Preview.Zoom);
            page.Wheel(page.One<PreviewView>(), 120);
            Assert.Equal(0, scroll.VerticalOffset);
        }

        // With the settings beside it nothing scrolls around the picture: the wheel zooms, as before.
        using var other = new StudioStage(3);
        other.SwapDone();
        using var wide = new Page(other, other.SwapFrame());
        wide.Wheel(wide.One<PreviewView>(), 120);
        Assert.True(other.Preview.Zoom > 1);
    });

    [Fact]
    public void In_one_column_the_finished_maps_scroll_before_the_page_does() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapDone();
        stage.SwapPicture.ShowView(StudioPreviewPicture.ResultsView);
        using var page = new Page(stage, stage.SwapFrame(), 1100, 800, details: true);
        var results = StudioStage.Find<StudioScrollViewer>(page.One<StudioResultsList>()).Single();
        page.Wheel(results, -120);
        Assert.True(results.VerticalOffset > 0);
        Assert.Equal(0, page.One<StudioScrollViewer>().VerticalOffset);
        results.ScrollToEnd();
        page.Layout();
        page.Wheel(results, -120);
        Assert.True(page.One<StudioScrollViewer>().VerticalOffset > 0);
    });

    [Fact]
    public void The_keyboard_moves_the_line_between_before_and_after() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        using var page = new Page(stage, stage.SwapFrame());
        var picture = page.One<StudioPictureHost>(h => h.HasKeys);
        Assert.Equal("Picture", UIElementAutomationPeer.CreatePeerForElement(picture)?.GetName());
        Assert.True(picture.Focus());
        page.Press(picture, Key.Left);
        Assert.Equal(0.5, stage.Preview.Split); // only a before: there is no line
        stage.SwapDone();
        page.Layout();
        page.Press(picture, Key.Left);
        page.Press(picture, Key.Left);
        Assert.Equal(0.4, stage.Preview.Split, 6);
        page.Press(picture, Key.Right);
        Assert.Equal(0.45, stage.Preview.Split, 6);
        page.Press(picture, Key.Add);
        Assert.Equal(1.25, stage.Preview.Zoom, 6);
        page.Press(picture, Key.Home);
        Assert.Equal(1, stage.Preview.Zoom);
    });

    [Fact]
    public void A_message_takes_the_pictures_place() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        using var page = new Page(stage, stage.SwapFrame());
        Assert.True(StudioStage.IsShown(page.One<PreviewView>()));
        var all = StudioStage.Sources(false);
        stage.Preview.Update(all with { Tiles = [.. all.Tiles.Where(t => t.Zone != TextureSlots.Torso)] });
        page.Layout();
        Assert.False(StudioStage.IsShown(page.One<PreviewView>()));
    });

    [Fact]
    public void The_second_click_of_a_double_click_on_a_look_does_nothing() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(12);
        stage.PickBoth();
        using var page = new Page(stage, stage.SwapFrame());
        var tick = page.One<CheckBox>();
        Assert.False(Click(2).Handled);
        stage.FaceCard.IsPicking = true;
        page.Layout();
        stage.FaceCard.Picker!.ChooseCommand.Execute(stage.FaceCard.Picker.Rows[3]);
        page.Layout();
        Assert.True(Click(2).Handled);
        Assert.False(Click(1).Handled);

        MouseButtonEventArgs Click(int count)
        {
            var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
            typeof(MouseButtonEventArgs).GetField("_count", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(e, count);
            tick.RaiseEvent(e);
            return e;
        }
    });

    [Fact]
    public void Typing_in_a_list_finds_the_name() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(40);
        stage.PickBoth();
        stage.FaceCard.IsPicking = true;
        using var page = new Page(stage, stage.SwapFrame());
        var list = page.One<StudioPickerList>();
        Type(list, "j");
        Assert.StartsWith("Juniper", ((StudioLookRow)list.SelectedItem).Item.Label);
        // "V" is how the type's own name starts.
        var before = list.SelectedItem;
        StudioStage.Pump(Task.Delay(1100));
        Type(list, "v");
        Assert.Same(before, list.SelectedItem);
        Assert.Equal(["Label", "Label", "Label"], StudioStage.Find<StudioChoiceList>(page.Frame).Take(3).Select(TextSearch.GetTextPath));

        static void Type(StudioPickerList list, string text) =>
            list.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, list, text)) { RoutedEvent = UIElement.TextInputEvent });
    });

    // ------------------------------ 13, 14: the settings ------------------------------

    [Fact]
    public void Drop_down_lists_are_neutral_in_the_frame_and_plain_text_is_light() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        using var page = new Page(stage, stage.ConvertFrame());
        var list = page.One<ComboBox>();
        var neutral = ((SolidColorBrush)page.Frame.FindResource("StudioTrackFillBrush")).Color;
        foreach (var key in new[] { "ComboBoxItemPillFillBrush", "ComboBoxBorderBrushFocused" })
        {
            Assert.Equal(neutral, ((SolidColorBrush)list.FindResource(key)).Color);
            Assert.NotEqual(neutral, ((SolidColorBrush)page.Root.FindResource(key)).Color);
        }
        var plain = page.One<TextBlock>(t => t.Text == "24 files");
        Assert.Equal(((SolidColorBrush)page.Frame.FindResource("TextFillColorPrimaryBrush")).Color, ((SolidColorBrush)plain.Foreground).Color);
        Assert.Contains(StudioStage.Find<Button>(page.Frame), b => b.Content is StudioAction { Label: "Check again" } && StudioStage.IsShown(b));
    });

    [Fact]
    public void Four_choices_in_the_narrow_column_stand_in_two_rows() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        using var page = new Page(stage, stage.ConvertFrame(), 960, 800);
        var sizes = StudioStage.Find<StudioChoiceList>(page.Frame).First(l => l.Items.Count == 4 && l.Items[1] is StudioChoice { Label: "2048 px" });
        var items = StudioStage.Find<ListBoxItem>(sizes).ToList();
        Assert.Equal(2, items.Select(i => i.TransformToAncestor(sizes).Transform(default).Y).Distinct().Count());
        Assert.All(items, i => Assert.InRange(StudioStage.Find<TextBlock>(i).Single().ActualHeight, 10, 22));
    });

    [Fact]
    public void The_spots_say_what_they_are_and_only_those_in_sight_are_made() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        var spots = Enumerable.Range(1, 600).Select(i => new CleanupCandidate($"Spot {i}", "blemish", i == 2 ? "normal" : "diffuse", i, i, 4, (0, 0, 8, 8), 1, 16)).ToList();
        spots[2].IsEnabled = false;
        var list = new StudioSpotList { ItemsSource = spots };
        var frame = stage.SwapFrame();
        frame.Settings = list;
        using var page = new Page(stage, frame);
        var rows = StudioStage.Find<ListBoxItem>(list).ToList();
        Assert.InRange(rows.Count, 5, 60);
        Assert.Equal(["colour", "relief", "stays"], rows.Take(3).Select(r => StudioStage.Find<TextBlock>(r).First(t => t.Name == "What").Text));
        var rings = rows.Take(3).Select(r => StudioStage.Find<Ellipse>(r).Single()).ToList();
        Assert.Empty(rings[0].StrokeDashArray);
        Assert.NotEmpty(rings[2].StrokeDashArray);
        Assert.NotSame(spots[2].KindBrush, rings[2].Stroke);

        rows[0].Focus();
        list.SelectedIndex = 0;
        page.Press(rows[0], Key.Space);
        Assert.False(spots[0].IsEnabled);
        // Picked on the picture: the list goes there.
        page.Button("Swap the body").Focus();
        list.SelectedItem = spots[500];
        page.Layout();
        Assert.Contains(StudioStage.Find<ListBoxItem>(list), r => r.DataContext == spots[500]);
    });
}
