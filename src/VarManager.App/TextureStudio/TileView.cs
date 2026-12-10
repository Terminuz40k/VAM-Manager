using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The Cleanup tab's tile view (T9-2): the tile's diffuse with every found spot outlined, colour-coded
/// by what found it, with zoom (wheel, about the pointer) and pan (drag). A click on a spot ticks or
/// unticks it. Everything is drawn in <see cref="OnRender"/>: one image and one outline per spot, never
/// an element per texel or per spot.
/// </summary>
public sealed class TileView : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(TileView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ResolutionProperty = DependencyProperty.Register(
        nameof(Resolution), typeof(int), typeof(TileView), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CandidatesProperty = DependencyProperty.Register(
        nameof(Candidates), typeof(IEnumerable), typeof(TileView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnCandidatesChanged));

    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(
        nameof(Selected), typeof(CleanupCandidate), typeof(TileView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
        nameof(Zoom), typeof(double), typeof(TileView), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnZoomChanged));

    private static readonly string[] Kinds = [CandidateKinds.Diffuse, CandidateKinds.Normal, CandidateKinds.Both, CandidateKinds.Hair];

    private static readonly Dictionary<string, Pen> Pens = Kinds.ToDictionary(k => k, k => Frozen(new Pen(CandidateColors.BrushFor(k), 1.5)));
    private static readonly Dictionary<string, Pen> SelectedPens = Kinds.ToDictionary(k => k, k => Frozen(new Pen(CandidateColors.BrushFor(k), 3)));
    private static readonly Pen OffPen = Frozen(new Pen(CandidateColors.OffBrush, 1.5) { DashStyle = DashStyles.Dash });
    private static readonly Pen OffSelectedPen = Frozen(new Pen(CandidateColors.OffBrush, 3) { DashStyle = DashStyles.Dash });
    private static readonly Pen Halo = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 3.5));

    /// <summary>The smallest ring on screen, in pixels; the click test uses the same size.</summary>
    private const double MinRingPixels = 5;

    /// <summary>A click this many screen pixels off an outline still hits it.</summary>
    private const double ClickSlack = 4;

    private Vector _pan;
    private Point? _down;
    private Point _last;
    private bool _dragged;

    public TileView()
    {
        ClipToBounds = true;
        Focusable = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Cursor = Cursors.Hand;
    }

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>The tile's size in texels (the candidates' coordinates); the image's pixel size when 0.</summary>
    public int Resolution
    {
        get => (int)GetValue(ResolutionProperty);
        set => SetValue(ResolutionProperty, value);
    }

    public IEnumerable? Candidates
    {
        get => (IEnumerable?)GetValue(CandidatesProperty);
        set => SetValue(CandidatesProperty, value);
    }

    public CleanupCandidate? Selected
    {
        get => (CleanupCandidate?)GetValue(SelectedProperty);
        set => SetValue(SelectedProperty, value);
    }

    /// <summary>1 fits the tile in the view.</summary>
    public double Zoom
    {
        get => (double)GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    private double Texels => Resolution > 0 ? Resolution : Source is { } s ? Math.Max(1, s.Width) : 1;

    /// <summary>Screen pixels per texel.</summary>
    private double Scale => Math.Min(ActualWidth, ActualHeight) / Texels * Zoom;

    /// <summary>Where texel (0, 0)'s corner is on screen: centred at zoom 1, then moved by the pan.</summary>
    private Point Origin
    {
        get
        {
            var size = Texels * Scale;
            return new Point((ActualWidth - size) / 2 + _pan.X, (ActualHeight - size) / 2 + _pan.Y);
        }
    }

    /// <summary>A screen point in texels (continuous).</summary>
    public Point ToTexels(Point screen)
    {
        var o = Origin;
        return new Point((screen.X - o.X) / Scale, (screen.Y - o.Y) / Scale);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;
        var scale = Scale;
        var o = Origin;
        var size = Texels * scale;
        if (Source is { } image)
            dc.DrawImage(image, new Rect(o.X, o.Y, size, size));
        if (Candidates is null)
            return;

        var selected = Selected;
        foreach (var c in Candidates.OfType<CleanupCandidate>())
        {
            var isSelected = ReferenceEquals(c, selected);
            var pen = c.IsEnabled
                ? (isSelected ? SelectedPens : Pens).GetValueOrDefault(c.Kind, Pens[CandidateKinds.Diffuse])
                : isSelected ? OffSelectedPen : OffPen;
            if (c.Kind == CandidateKinds.Hair)
            {
                var b = c.Box;
                var rect = new Rect(o.X + b.X * scale, o.Y + b.Y * scale, Math.Max(2, b.Width * scale), Math.Max(2, b.Height * scale));
                dc.DrawRectangle(null, Halo, rect);
                dc.DrawRectangle(null, pen, rect);
            }
            else
            {
                var center = new Point(o.X + (c.X + 0.5) * scale, o.Y + (c.Y + 0.5) * scale);
                // At least 5 screen px, so a small spot on a fitted 4096 tile is still a ring to click.
                var r = Math.Max(MinRingPixels, CleanupCandidateList.OutlineRadius(c) * scale);
                dc.DrawEllipse(null, Halo, center, r, r);
                dc.DrawEllipse(null, pen, center, r, r);
            }
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = true; // the tab scrolls otherwise
        var at = e.GetPosition(this);
        var before = ToTexels(at);
        var zoom = Math.Clamp(Zoom * (e.Delta > 0 ? 1.25 : 0.8), CleanupTabViewModel.MinZoom, CleanupTabViewModel.MaxZoom);
        if (zoom == Zoom)
            return;
        SetCurrentValue(ZoomProperty, zoom);
        // Keep the texel under the pointer where it was.
        var after = ToTexels(at);
        _pan += new Vector((after.X - before.X) * Scale, (after.Y - before.Y) * Scale);
        ClampPan();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        _down = e.GetPosition(this);
        _last = _down.Value;
        _dragged = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_down is not { } down || e.LeftButton != MouseButtonState.Pressed)
            return;
        var at = e.GetPosition(this);
        if (!_dragged && (at - down).Length < 4)
            return;
        _dragged = true;
        Cursor = Cursors.SizeAll;
        _pan += at - _last;
        _last = at;
        ClampPan();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
        Cursor = Cursors.Hand;
        if (_down is not null && !_dragged && DataContext is CleanupTabViewModel tab)
        {
            // A click, not a drag: the tab ticks or unticks the spot under it.
            var texel = ToTexels(e.GetPosition(this));
            tab.ToggleAt(texel.X, texel.Y, ClickSlack / Scale, MinRingPixels / Scale);
        }
        _down = null;
        e.Handled = true;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        ClampPan();
    }

    /// <summary>Keeps some of the tile in view: at zoom 1 it is centred, zoomed in its edges can't leave the view's middle.</summary>
    private void ClampPan()
    {
        var size = Texels * Scale;
        var maxX = Math.Max(0, (size - ActualWidth) / 2 + ActualWidth / 2);
        var maxY = Math.Max(0, (size - ActualHeight) / 2 + ActualHeight / 2);
        if (Zoom <= 1)
            _pan = default;
        else
            _pan = new Vector(Math.Clamp(_pan.X, -maxX, maxX), Math.Clamp(_pan.Y, -maxY, maxY));
    }

    private static void OnZoomChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (TileView)d;
        // Zoomed in, texels show as squares, so a spot's edge is where it really is.
        RenderOptions.SetBitmapScalingMode(view, (double)e.NewValue >= 4 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        if ((double)e.NewValue <= 1)
            view._pan = default;
        else
            view._pan *= (double)e.NewValue / Math.Max(1e-6, (double)e.OldValue);
        view.ClampPan();
    }

    private static void OnCandidatesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (TileView)d;
        if (e.OldValue is INotifyCollectionChanged oldList)
            oldList.CollectionChanged -= view.OnCollectionChanged;
        if (e.OldValue is IEnumerable oldItems)
            view.Unwatch(oldItems);
        if (e.NewValue is INotifyCollectionChanged newList)
            newList.CollectionChanged += view.OnCollectionChanged;
        if (e.NewValue is IEnumerable newItems)
            view.Watch(newItems);
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            Unwatch(e.OldItems);
        if (e.NewItems is not null)
            Watch(e.NewItems);
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var item in _watched.ToList())
                item.PropertyChanged -= OnItemChanged;
            _watched.Clear();
            if (Candidates is not null)
                Watch(Candidates);
        }
        InvalidateVisual();
    }

    private readonly HashSet<INotifyPropertyChanged> _watched = [];

    private void Watch(IEnumerable items)
    {
        foreach (var item in items.OfType<INotifyPropertyChanged>())
        {
            if (_watched.Add(item))
                item.PropertyChanged += OnItemChanged;
        }
    }

    private void Unwatch(IEnumerable items)
    {
        foreach (var item in items.OfType<INotifyPropertyChanged>())
        {
            if (_watched.Remove(item))
                item.PropertyChanged -= OnItemChanged;
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
