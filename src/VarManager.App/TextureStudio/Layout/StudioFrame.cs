// HOW TO BUILD A TEXTURE STUDIO TAB ON THESE PARTS (U3-1). A full example: StudioStage.cs in the App tests (Cleanup, Convert, Body swap).
//
// The page: merge StudioParts.xaml, put a StudioFrame in the tab and bind its slots to view models; each draws itself.
//   SourceBar, Settings (your own StackPanel), Sections (StudioFold rows at the bottom), Parts, Picture, ActionBar,
//   and Picker bound to the source bar's OpenPicker, which covers the settings while a card's picker is open. No sizes to set: the frame
//   follows the room it gets. Inside the settings: StudioField (label, value, help), StudioChoiceList (segments and tools),
//   StudioSpotList (ItemsSource = CleanupCandidate), StudioNoticeViewModel (something is missing, with buttons).
//
// Source: new StudioSourceBarViewModel(cards).
//   StudioSourceCardViewModel.ForStudio(caption, what, looks, looseMaps)      a look or a folder; follows both by itself, Back works
//   StudioSourceCardViewModel.ForFolder(caption, what, actions, emptyText)    Convert: own buttons; UseFolder(folder, name), FileCount, Problem
//   card.IsLocked = true while a run goes on. Problem is an error, Notice a one-line remark.
//
// Parts: new StudioPartStripViewModel(changed, zones). Parts start unavailable: part.Show("5 found") or part.Block("not in this look").
//   Change several in one go with strip.Update(() => ...): "changed" comes once, at the end. strip.Select(zone) keeps the wish
//   until that part is there. In "changed", call picture.ShowPart(part.Id).
//
// Picture: new StudioPreviewPicture(preview, results, ownViews). Own views: new StudioPictureView(id, label, content) with IsFirst,
//   IsOfPart, IsAvailable, HasPicture, Problem, Note, Zoom/ZoomStep/Fit hooks, Actions and Toggles. ShowPart(zone) may come before the
//   pictures; ShowView(id) switches (StudioPreviewPicture.ResultsView = the finished maps). BeforeNote is the note before a run.
//
// Bottom bar: new StudioActionBarViewModel(new StudioAction(label, command, Id: "automation id"), cancelCommand); Secondary = other buttons.
//   ShowReady, ShowBlocked(problems), ShowWaiting(why), ShowRunning(status, fraction), ShowCancelling, ShowCancelled, ShowDone, ShowFailed.
//   StoppedText says what a stopped run leaves behind.
//
// Results: new StudioResultsViewModel(open); Show(StudioResultFile.FromRun(...)). FromRun may read the disk: call it off the UI thread.

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>How the frame is laid out at a size (<see cref="StudioFrameLayout.For"/>).</summary>
/// <param name="IsStacked">The picture above the settings, in one page that scrolls.</param>
/// <param name="IsNarrow">Less than the full width: smaller chips, a narrower settings column.</param>
/// <param name="IsShort">Little height for the picture (150% scaling, or one column): the source cards and part chips take less.</param>
/// <param name="IsLow">Hardly any height (a window of 560 px): also the bottom bar goes down to one line of text, except to say what is wrong.</param>
/// <param name="SettingsWidth">The settings column's width; unused while stacked.</param>
public readonly record struct StudioFrameShape(bool IsStacked, bool IsNarrow, bool IsShort, bool IsLow, double SettingsWidth);

/// <summary>
/// The size rule of the Texture Studio page (U3-1). The room a tab gets is the window less the sidebar
/// (220), the page margins (48) and, when open, the details pane (325 by default): about 1310 of a
/// 1600 px window, 830 of 1100, 505 of 1100 with the details pane open.
/// <list type="bullet">
/// <item>The settings have their full width while the picture keeps <see cref="PictureKeeps"/>; below that the settings narrow first, down to <see cref="SettingsMin"/>.</item>
/// <item>Below <see cref="WideFrom"/>: smaller chips and segments, and the zoom sits on the picture instead of in the toolbar.</item>
/// <item>Below <see cref="StackBelow"/>: one column, picture first, then the settings; the page scrolls.</item>
/// <item>Lower than <see cref="ShortBelow"/>: the compact source cards and part chips. Lower than <see cref="LowBelow"/>: a bottom bar with one line of text too.</item>
/// </list>
/// The bottom bar is pinned in every case.
/// </summary>
public static class StudioFrameLayout
{
    public const double WideFrom = 960;
    public const double StackBelow = 620;
    public const double ShortBelow = 640;
    public const double LowBelow = 480;
    public const double SettingsFull = 344;
    public const double SettingsMin = 264;
    public const double Gap = 20;

    /// <summary>The picture keeps this width while the settings column can still narrow.</summary>
    public const double PictureKeeps = 520;

    /// <summary>Two columns lower than this aren't usable: the page scrolls instead of squeezing the picture away.</summary>
    public const double MinWorkHeight = 300;

    private const double StackedPictureMin = 320;
    private const double StackedPictureMax = 520;

    public static StudioFrameShape For(double width, double height)
    {
        if (double.IsNaN(width) || double.IsInfinity(width))
            width = WideFrom;
        var isShort = width < StackBelow || (!double.IsNaN(height) && height < ShortBelow);
        return new StudioFrameShape(width < StackBelow, width < WideFrom, isShort, !double.IsNaN(height) && height < LowBelow, Math.Clamp(width - Gap - PictureKeeps, SettingsMin, SettingsFull));
    }

    /// <summary>The picture panel's height while stacked: all of it fits under the source cards, and the first setting shows below it.</summary>
    public static double StackedPictureHeight(double visible) => Math.Clamp(visible * 0.6, StackedPictureMin, StackedPictureMax);
}

/// <summary>
/// The page frame of a Texture Studio tab (U3-1): the source bar on top, the settings on the left with the
/// closed sections at their bottom, the part strip and the picture on the right, and the bottom bar pinned.
/// Each slot takes a view model (drawn by its template in StudioParts.xaml) or an element.
/// <see cref="Picker"/>, when set, covers the settings column.
/// </summary>
[TemplatePart(Name = ScrollPart, Type = typeof(ScrollViewer))]
[TemplatePart(Name = BodyPart, Type = typeof(FrameworkElement))]
[TemplatePart(Name = SourcePart, Type = typeof(FrameworkElement))]
public sealed class StudioFrame : Control
{
    private const string ScrollPart = "PART_Scroll";
    private const string BodyPart = "PART_Body";
    private const string SourcePart = "PART_Source";

    public static readonly DependencyProperty SourceBarProperty = Slot(nameof(SourceBar));
    public static readonly DependencyProperty SettingsProperty = Slot(nameof(Settings));
    public static readonly DependencyProperty SectionsProperty = Slot(nameof(Sections));
    public static readonly DependencyProperty PartsProperty = Slot(nameof(Parts));
    public static readonly DependencyProperty PictureProperty = Slot(nameof(Picture));
    public static readonly DependencyProperty ActionBarProperty = Slot(nameof(ActionBar));

    private static readonly DependencyPropertyKey HasPickerPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasPicker), typeof(bool), typeof(StudioFrame), new PropertyMetadata(false));

    public static readonly DependencyProperty HasPickerProperty = HasPickerPropertyKey.DependencyProperty;

    public static readonly DependencyProperty PickerProperty = DependencyProperty.Register(
        nameof(Picker), typeof(object), typeof(StudioFrame), new PropertyMetadata(null, (d, e) =>
        {
            d.SetValue(HasPickerPropertyKey, e.NewValue is not null);
            if (e.NewValue is null)
                ((StudioFrame)d)._pickerClosed = Environment.TickCount64;
        }));

    /// <summary>The shape, inherited by everything in the frame, so a part's template can be compact.</summary>
    public static readonly DependencyProperty IsStackedProperty = Shape("IsStacked");
    public static readonly DependencyProperty IsNarrowProperty = Shape("IsNarrow");
    public static readonly DependencyProperty IsShortProperty = Shape("IsShort");
    public static readonly DependencyProperty IsLowProperty = Shape("IsLow");

    private static readonly DependencyPropertyKey SettingsColumnPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(SettingsColumn), typeof(GridLength), typeof(StudioFrame), new PropertyMetadata(new GridLength(StudioFrameLayout.SettingsFull)));

    public static readonly DependencyProperty SettingsColumnProperty = SettingsColumnPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey PictureHeightPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(PictureHeight), typeof(double), typeof(StudioFrame), new PropertyMetadata(double.NaN));

    public static readonly DependencyProperty PictureHeightProperty = PictureHeightPropertyKey.DependencyProperty;

    /// <summary>Fluent's accent in a drop-down list (its focus line, the mark of the chosen row), and what it is in the frame.</summary>
    private static readonly (string Fluent, string Ours)[] NeutralKeys =
    [
        ("ComboBoxBorderBrushFocused", "StudioTrackFillBrush"),
        ("ComboBoxItemPillFillBrush", "StudioTrackFillBrush"),
    ];

    /// <summary>Longer than any double-click time Windows allows (900 ms).</summary>
    private const long DoubleClickMs = 1000;

    private ScrollViewer? _scroll;
    private long _pickerClosed = -DoubleClickMs;
    private FrameworkElement? _body;
    private FrameworkElement? _source;

    static StudioFrame()
    {
        FocusableProperty.OverrideMetadata(typeof(StudioFrame), new FrameworkPropertyMetadata(false));
    }

    public object? SourceBar { get => GetValue(SourceBarProperty); set => SetValue(SourceBarProperty, value); }

    public object? Settings { get => GetValue(SettingsProperty); set => SetValue(SettingsProperty, value); }

    /// <summary>The closed sections (<see cref="StudioFold"/>): Map files, Earlier runs, Technical details.</summary>
    public object? Sections { get => GetValue(SectionsProperty); set => SetValue(SectionsProperty, value); }

    public object? Parts { get => GetValue(PartsProperty); set => SetValue(PartsProperty, value); }

    public object? Picture { get => GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    public object? ActionBar { get => GetValue(ActionBarProperty); set => SetValue(ActionBarProperty, value); }

    /// <summary>The open picker (<see cref="StudioSourceBarViewModel.OpenPicker"/>), or null.</summary>
    public object? Picker { get => GetValue(PickerProperty); set => SetValue(PickerProperty, value); }

    public bool HasPicker => (bool)GetValue(HasPickerProperty);

    public GridLength SettingsColumn => (GridLength)GetValue(SettingsColumnProperty);

    /// <summary>The picture panel's height while stacked; not a number otherwise.</summary>
    public double PictureHeight => (double)GetValue(PictureHeightProperty);

    public static bool GetIsStacked(DependencyObject o) => (bool)o.GetValue(IsStackedProperty);

    public static void SetIsStacked(DependencyObject o, bool value) => o.SetValue(IsStackedProperty, value);

    public static bool GetIsNarrow(DependencyObject o) => (bool)o.GetValue(IsNarrowProperty);

    public static void SetIsNarrow(DependencyObject o, bool value) => o.SetValue(IsNarrowProperty, value);

    public static bool GetIsShort(DependencyObject o) => (bool)o.GetValue(IsShortProperty);

    public static void SetIsShort(DependencyObject o, bool value) => o.SetValue(IsShortProperty, value);

    public static bool GetIsLow(DependencyObject o) => (bool)o.GetValue(IsLowProperty);

    public static void SetIsLow(DependencyObject o, bool value) => o.SetValue(IsLowProperty, value);

    public override void OnApplyTemplate()
    {
        if (_scroll is not null)
            _scroll.SizeChanged -= OnPartSized;
        if (_source is not null)
            _source.SizeChanged -= OnPartSized;
        base.OnApplyTemplate();
        foreach (var (fluent, ours) in NeutralKeys)
        {
            if (TryFindResource(ours) is { } brush)
                Resources[fluent] = brush;
        }
        _scroll = GetTemplateChild(ScrollPart) as ScrollViewer;
        _body = GetTemplateChild(BodyPart) as FrameworkElement;
        _source = GetTemplateChild(SourcePart) as FrameworkElement;
        if (_scroll is not null)
            _scroll.SizeChanged += OnPartSized;
        if (_source is not null)
            _source.SizeChanged += OnPartSized;
        SizeBody();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var shape = StudioFrameLayout.For(constraint.Width, constraint.Height);
        var wasStacked = GetIsStacked(this);
        SetIsStacked(this, shape.IsStacked);
        SetIsNarrow(this, shape.IsNarrow);
        SetIsShort(this, shape.IsShort);
        SetIsLow(this, shape.IsLow);
        SetValue(SettingsColumnPropertyKey, new GridLength(shape.SettingsWidth));
        if (wasStacked != shape.IsStacked)
            SizeBody();
        return base.MeasureOverride(constraint);
    }

    /// <summary>
    /// A click on a row closes the picker, so the second click of a double-click would land on the setting that was
    /// under it. It does nothing instead.
    /// </summary>
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ClickCount > 1 && Environment.TickCount64 - _pickerClosed < DoubleClickMs)
            e.Handled = true;
    }

    private void OnPartSized(object sender, SizeChangedEventArgs e) => SizeBody();

    /// <summary>
    /// Two columns fill the visible height, so each side scrolls (or zooms) by itself; in a very low window
    /// they keep a usable height and the page scrolls. Stacked, the page is as high as its contents.
    /// </summary>
    private void SizeBody()
    {
        if (_scroll is null || _body is null)
            return;
        var visible = _scroll.ActualHeight;
        if (visible <= 0)
            return;
        if (GetIsStacked(this))
        {
            SetValue(PictureHeightPropertyKey, StudioFrameLayout.StackedPictureHeight(visible));
            _body.Height = double.NaN;
        }
        else
        {
            SetValue(PictureHeightPropertyKey, double.NaN);
            _body.Height = Math.Max(visible, (_source?.ActualHeight ?? 0) + StudioFrameLayout.MinWorkHeight);
        }
    }

    private static DependencyProperty Slot(string name) =>
        DependencyProperty.Register(name, typeof(object), typeof(StudioFrame), new PropertyMetadata(null));

    private static DependencyProperty Shape(string name) =>
        DependencyProperty.RegisterAttached(name, typeof(bool), typeof(StudioFrame),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
}

/// <summary>
/// A scroll viewer that leaves the mouse wheel to the page around it when it has nothing (more) to scroll;
/// WPF's own swallows it. The settings column is one: stacked, the page scrolls instead.
/// </summary>
public sealed class StudioScrollViewer : ScrollViewer
{
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (ScrollableHeight <= 0 || (e.Delta > 0 && VerticalOffset <= 0) || (e.Delta < 0 && VerticalOffset >= ScrollableHeight))
            return;
        base.OnMouseWheel(e);
    }
}

/// <summary>
/// Around the picture (U3-1). In one column the page scrolls under the mouse wheel, also over the picture, which
/// then zooms with Ctrl+wheel; a list in the picture's place scrolls itself first. Over the preview it also takes the
/// keyboard: Left and Right move the line between before and after, Plus and Minus zoom, Home shows the whole part.
/// </summary>
public sealed class StudioPictureHost : Decorator
{
    /// <summary>How far one press of Left or Right moves the line.</summary>
    public const double SplitStep = 0.05;

    public static readonly DependencyProperty HasKeysProperty = DependencyProperty.Register(
        nameof(HasKeys), typeof(bool), typeof(StudioPictureHost), new PropertyMetadata(false, (d, e) => ((StudioPictureHost)d).Focusable = (bool)e.NewValue));

    /// <summary>It is the preview's host and takes the keys.</summary>
    public bool HasKeys { get => (bool)GetValue(HasKeysProperty); set => SetValue(HasKeysProperty, value); }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (e.Handled || HasKeys || !StudioFrame.GetIsStacked(this) || Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || ScrollsItself(e.OriginalSource))
            return;
        e.Handled = true;
        (VisualTreeHelper.GetParent(this) as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
    }

    private bool ScrollsItself(object source)
    {
        for (var at = source as DependencyObject; at is not null && at != this; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if (at is ScrollViewer)
                return true;
        }
        return false;
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (HasKeys)
            Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !HasKeys || DataContext is not StudioPreviewViewModel preview || Keyboard.Modifiers != ModifierKeys.None)
            return;
        switch (e.Key)
        {
            case Key.Left or Key.Right when preview is { IsSeamStrip: false, Before: not null, After: not null }:
                preview.Split += e.Key == Key.Left ? -SplitStep : SplitStep;
                break;
            case Key.Add or Key.OemPlus when !preview.IsSeamStrip:
                preview.ZoomAt(1.25, 0.5, 0.5);
                break;
            case Key.Subtract or Key.OemMinus when !preview.IsSeamStrip:
                preview.ZoomAt(0.8, 0.5, 0.5);
                break;
            case Key.Home when !preview.IsSeamStrip:
                preview.ResetView();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Without one the picture doesn't exist for a screen reader.</summary>
    protected override AutomationPeer? OnCreateAutomationPeer() => HasKeys ? new PicturePeer(this) : null;

    private sealed class PicturePeer(StudioPictureHost owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(StudioPictureHost);
    }
}

/// <summary>
/// The joined choices (U3-1), each as wide: on one line, or on two or more when a word wouldn't fit its part (four
/// choices in a narrow settings column). The last line's choices share its width.
/// </summary>
public sealed class StudioSegmentsPanel : Panel
{
    /// <summary>Kept free in each part, because the chosen word is bold and a little wider.</summary>
    private const double Slack = 6;

    private int _columns = 1;

    /// <summary>How many choices fit on a line of <paramref name="width"/> when the widest needs <paramref name="widest"/>: all, or half of them, and so on.</summary>
    public static int Columns(int count, double widest, double width)
    {
        var columns = Math.Max(1, count);
        while (columns > 1 && widest + Slack > width / columns)
            columns = (columns + 1) / 2;
        return columns;
    }

    protected override Size MeasureOverride(Size available)
    {
        var children = InternalChildren.Cast<UIElement>().ToList();
        if (children.Count == 0)
            return default;
        foreach (var child in children)
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var widest = children.Max(c => c.DesiredSize.Width);
        if (double.IsInfinity(available.Width))
        {
            _columns = children.Count;
            return new Size((widest + Slack) * _columns, children.Max(c => c.DesiredSize.Height));
        }
        _columns = Columns(children.Count, widest, available.Width);
        double height = 0;
        foreach (var line in children.Chunk(_columns))
        {
            foreach (var child in line)
                child.Measure(new Size(available.Width / line.Length, double.PositiveInfinity));
            height += line.Max(c => c.DesiredSize.Height);
        }
        return new Size(available.Width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double y = 0;
        foreach (var line in InternalChildren.Cast<UIElement>().Chunk(_columns))
        {
            var height = line.Max(c => c.DesiredSize.Height);
            for (var i = 0; i < line.Length; i++)
                line[i].Arrange(new Rect(final.Width / line.Length * i, y, final.Width / line.Length, height));
            y += height;
        }
        return final;
    }
}

/// <summary>
/// The bottom bar's two sides (U3-1): the text, then the buttons at the right end of the same line. When that would
/// leave the text less than <see cref="TextKeeps"/>, the buttons get a line of their own under it, and wrap there.
/// </summary>
public sealed class StudioActionBarPanel : Panel
{
    private const double Gap = 14;

    public static readonly DependencyProperty LineGapProperty = DependencyProperty.Register(
        nameof(LineGap), typeof(double), typeof(StudioActionBarPanel), new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty TextKeepsProperty = DependencyProperty.Register(
        nameof(TextKeeps), typeof(double), typeof(StudioActionBarPanel), new FrameworkPropertyMetadata(260.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private bool _twoLines;

    /// <summary>The text keeps this width beside the buttons; less in a low window, where a second line costs more.</summary>
    public double TextKeeps { get => (double)GetValue(TextKeepsProperty); set => SetValue(TextKeepsProperty, value); }

    /// <summary>Between the text and the buttons under it.</summary>
    public double LineGap { get => (double)GetValue(LineGapProperty); set => SetValue(LineGapProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren is not [UIElement text, UIElement buttons])
            return default;
        buttons.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _twoLines = buttons.DesiredSize.Width + Gap + TextKeeps > available.Width;
        if (_twoLines)
            buttons.Measure(new Size(available.Width, double.PositiveInfinity));
        var width = _twoLines ? available.Width : Math.Max(0, available.Width - buttons.DesiredSize.Width - Gap);
        text.Measure(new Size(width, double.PositiveInfinity));
        return new Size(
            double.IsInfinity(available.Width) ? text.DesiredSize.Width + Gap + buttons.DesiredSize.Width : available.Width,
            _twoLines ? text.DesiredSize.Height + LineGap + buttons.DesiredSize.Height : Math.Max(text.DesiredSize.Height, buttons.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren is not [UIElement text, UIElement buttons])
            return final;
        var need = buttons.DesiredSize;
        if (_twoLines)
        {
            text.Arrange(new Rect(0, 0, final.Width, text.DesiredSize.Height));
            buttons.Arrange(new Rect(0, text.DesiredSize.Height + LineGap, final.Width, need.Height));
        }
        else
        {
            text.Arrange(new Rect(0, (final.Height - text.DesiredSize.Height) / 2, Math.Max(0, final.Width - need.Width - Gap), text.DesiredSize.Height));
            buttons.Arrange(new Rect(Math.Max(0, final.Width - need.Width), (final.Height - need.Height) / 2, need.Width, need.Height));
        }
        return final;
    }
}

/// <summary>The bottom bar's buttons from the right end (U3-1), the main one last; on more lines when they don't fit on one.</summary>
public sealed class StudioButtonsPanel : Panel
{
    private const double LineGap = 6;

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(StudioButtonsPanel), new FrameworkPropertyMetadata(14.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in InternalChildren)
            child.Measure(new Size(available.Width, double.PositiveInfinity));
        var lines = Lines(available.Width);
        return lines.Count == 0 ? default
            : new Size(Math.Min(lines.Max(LineWidth), available.Width), lines.Sum(l => l.Max(c => c.DesiredSize.Height)) + (lines.Count - 1) * LineGap);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (UIElement child in InternalChildren)
        {
            if (child.DesiredSize.Width <= 0)
                child.Arrange(default);
        }
        double y = 0;
        foreach (var line in Lines(final.Width))
        {
            var height = line.Max(c => c.DesiredSize.Height);
            var x = Math.Max(0, final.Width - LineWidth(line));
            foreach (var child in line)
            {
                var size = child.DesiredSize;
                child.Arrange(new Rect(x, y + (height - size.Height) / 2, Math.Min(size.Width, final.Width), size.Height));
                x += size.Width + Spacing;
            }
            y += height + LineGap;
        }
        return final;
    }

    private double LineWidth(List<UIElement> line) => line.Sum(c => c.DesiredSize.Width) + (line.Count - 1) * Spacing;

    private List<List<UIElement>> Lines(double width)
    {
        var lines = new List<List<UIElement>>();
        double used = 0;
        foreach (var child in InternalChildren.Cast<UIElement>().Where(c => c.DesiredSize.Width > 0))
        {
            var needs = child.DesiredSize.Width;
            if (lines.Count > 0 && used + Spacing + needs <= width + 0.01)
            {
                lines[^1].Add(child);
                used += Spacing + needs;
                continue;
            }
            lines.Add([child]);
            used = needs;
        }
        return lines;
    }
}

/// <summary>
/// The picture's toolbar (U3-1): children from left to right with a gap, on a second line when they don't fit;
/// the last one (the zoom) sits at the right end of its line.
/// </summary>
public sealed class StudioToolbarPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(StudioToolbarPanel), new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>The gap between two lines.</summary>
    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(StudioToolbarPanel), new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    public double LineSpacing { get => (double)GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        foreach (UIElement child in InternalChildren)
            child.Measure(new Size(available.Width, double.PositiveInfinity));
        return Flow(available.Width, null);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Flow(final.Width, (child, rect) => child.Arrange(rect));
        return final;
    }

    private Size Flow(double width, Action<UIElement, Rect>? place)
    {
        var shown = InternalChildren.Cast<UIElement>().Where(c => c.DesiredSize.Width > 0).ToList();
        var last = InternalChildren.Count > 0 ? InternalChildren[^1] : null;
        double y = 0, widest = 0;
        var line = new List<UIElement>();
        double used = 0;
        foreach (var child in shown)
        {
            var needs = child.DesiredSize.Width + (line.Count > 0 ? Spacing : 0);
            if (line.Count > 0 && used + needs > width + 0.01)
            {
                EndLine();
                needs = child.DesiredSize.Width;
            }
            line.Add(child);
            used += needs;
        }
        EndLine();
        foreach (UIElement child in InternalChildren)
        {
            if (child.DesiredSize.Width <= 0)
                place?.Invoke(child, default);
        }
        return new Size(double.IsInfinity(width) ? widest : Math.Min(widest, width), Math.Max(0, y - LineSpacing));

        void EndLine()
        {
            if (line.Count == 0)
                return;
            var height = line.Max(c => c.DesiredSize.Height);
            double x = 0;
            foreach (var child in line)
            {
                var size = child.DesiredSize;
                var left = child == last && !double.IsInfinity(width) ? Math.Max(x, width - size.Width) : x;
                place?.Invoke(child, new Rect(left, y + (height - size.Height) / 2, Math.Min(size.Width, Math.Max(0, width - left)), size.Height));
                x = left + size.Width + Spacing;
            }
            widest = Math.Max(widest, used);
            y += height + LineSpacing;
            line.Clear();
            used = 0;
        }
    }
}

/// <summary>
/// The part chips on one line (U3-1), so the strip never takes height from the picture. Chips that don't fit are
/// shortened, the widest first; with very little room (<see cref="IsTightProperty"/>) they go without their picture.
/// </summary>
public sealed class StudioPartsPanel : Panel
{
    /// <summary>Less than this per chip: no room for the pictures.</summary>
    public const double TightBelow = 110;

    public static readonly DependencyProperty IsTightProperty = DependencyProperty.RegisterAttached(
        "IsTight", typeof(bool), typeof(StudioPartsPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    private double[] _widths = [];

    public static bool GetIsTight(DependencyObject element) => (bool)element.GetValue(IsTightProperty);

    public static void SetIsTight(DependencyObject element, bool value) => element.SetValue(IsTightProperty, value);

    /// <summary>The widths the chips get: as wide as they need, or the widest ones cut down to one common width.</summary>
    public static double[] Share(IReadOnlyList<double> needed, double width)
    {
        var widths = needed.ToArray();
        if (widths.Sum() <= width)
            return widths;
        var left = width;
        var order = Enumerable.Range(0, widths.Length).OrderBy(i => widths[i]).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            widths[order[i]] = Math.Max(0, Math.Min(widths[order[i]], left / (order.Count - i)));
            left -= widths[order[i]];
        }
        return widths;
    }

    protected override Size MeasureOverride(Size available)
    {
        SetIsTight(this, available.Width < TightBelow * InternalChildren.Count);
        var children = InternalChildren.Cast<UIElement>().ToList();
        foreach (var child in children)
            child.Measure(new Size(double.PositiveInfinity, available.Height));
        _widths = Share([.. children.Select(c => c.DesiredSize.Width)], available.Width);
        for (var i = 0; i < children.Count; i++)
        {
            if (_widths[i] < children[i].DesiredSize.Width)
                children[i].Measure(new Size(_widths[i], available.Height));
        }
        return new Size(_widths.Sum(), children.Count == 0 ? 0 : children.Max(c => c.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        for (var i = 0; i < InternalChildren.Count && i < _widths.Length; i++)
        {
            InternalChildren[i].Arrange(new Rect(x, 0, _widths[i], final.Height));
            x += _widths[i];
        }
        return final;
    }
}
