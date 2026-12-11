using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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

    /// <summary>The painted layers (T9-2b), drawn over the tile in their colours.</summary>
    public static readonly DependencyProperty LayersProperty = DependencyProperty.Register(
        nameof(Layers), typeof(IEnumerable), typeof(TileView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnLayersChanged));

    /// <summary>True when a press paints (a brush or the eraser), not ticks spots.</summary>
    public static readonly DependencyProperty IsBrushProperty = DependencyProperty.Register(
        nameof(IsBrush), typeof(bool), typeof(TileView), new FrameworkPropertyMetadata(false, OnBrushChanged));

    /// <summary>The brush's diameter in texels; the cursor ring shows it.</summary>
    public static readonly DependencyProperty BrushSizeProperty = DependencyProperty.Register(
        nameof(BrushSize), typeof(double), typeof(TileView), new FrameworkPropertyMetadata(24.0, OnBrushChanged));

    /// <summary>T7-7: a place to centre the view on (a click in the details pane); a new value each time.</summary>
    public static readonly DependencyProperty FocusTargetProperty = DependencyProperty.Register(
        nameof(FocusTarget), typeof(TileFocus), typeof(TileView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnFocusTargetChanged));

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

    private static readonly Pen RingOuter = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), 3));
    private static readonly Pen RingInner = Frozen(new Pen(Brushes.White, 1.2));

    /// <summary>The cursor ring, a child visual over the tile, so moving it never redraws the tile.</summary>
    private readonly DrawingVisual _ring = new();
    private readonly Dictionary<CleanupMaskLayer, LayerBitmap> _bitmaps = [];
    private bool _painting;
    private Point? _rightDown;
    private Point _rightLast;
    private Point? _hover;

    /// <summary>A layer's bitmap at its preview size, and what it was last drawn from.</summary>
    private sealed class LayerBitmap
    {
        public PaintedMask? Mask;
        public int Revision = -1;
        public WriteableBitmap? Bitmap;
    }

    public TileView()
    {
        ClipToBounds = true;
        Focusable = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Cursor = Cursors.Hand;
        AddVisualChild(_ring);
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => index == 0 ? _ring : throw new ArgumentOutOfRangeException(nameof(index));

    public TileFocus? FocusTarget
    {
        get => (TileFocus?)GetValue(FocusTargetProperty);
        set => SetValue(FocusTargetProperty, value);
    }

    /// <summary>Centres the view on a place in texels (continuous), at the zoom already set.</summary>
    public void CentreOn(double x, double y)
    {
        var scale = Scale;
        _pan = new Vector(scale * (Texels / 2 - x), scale * (Texels / 2 - y));
        ClampPan();
        InvalidateVisual();
    }

    private static void OnFocusTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is TileFocus focus)
            ((TileView)d).CentreOn(focus.X, focus.Y);
    }

    public IEnumerable? Layers
    {
        get => (IEnumerable?)GetValue(LayersProperty);
        set => SetValue(LayersProperty, value);
    }

    public bool IsBrush
    {
        get => (bool)GetValue(IsBrushProperty);
        set => SetValue(IsBrushProperty, value);
    }

    public double BrushSize
    {
        get => (double)GetValue(BrushSizeProperty);
        set => SetValue(BrushSizeProperty, value);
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

    /// <summary>The tile's size in texels: <see cref="Resolution"/>, else the image's pixel width (not its DPI-dependent width).</summary>
    private double Texels => Resolution > 0 ? Resolution
        : Source is BitmapSource b ? Math.Max(1, b.PixelWidth)
        : Source is { } s ? Math.Max(1, s.Width) : 1;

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
        foreach (var layer in Layers?.OfType<CleanupMaskLayer>() ?? [])
        {
            if (layer.IsVisible && Bitmap(layer) is { } bitmap)
                dc.DrawImage(bitmap, new Rect(o.X, o.Y, size, size));
        }
        DrawRing();
        if (Candidates is null)
            return;

        var selected = Selected;
        foreach (var c in Candidates.OfType<CleanupCandidate>())
        {
            if (!c.IsShown)
                continue;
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

    /// <summary>
    /// The layer's bitmap, brought up to date: the dirty part of the mask's preview after a stroke, all of
    /// it after a new mask, region, op or visibility. Each pixel is the layer's colour at the coverage the
    /// job will get (the painting applied to its region).
    /// </summary>
    private WriteableBitmap? Bitmap(CleanupMaskLayer layer)
    {
        if (layer.Mask is not { } mask)
        {
            _bitmaps.Remove(layer);
            return null;
        }
        if (!_bitmaps.TryGetValue(layer, out var entry))
            _bitmaps[layer] = entry = new LayerBitmap();
        var p = mask.PreviewSize;
        MaskRect dirty;
        if (entry.Bitmap is null || !ReferenceEquals(entry.Mask, mask) || entry.Revision != layer.Revision || entry.Bitmap.PixelWidth != p)
        {
            entry.Bitmap = new WriteableBitmap(p, p, 96, 96, PixelFormats.Pbgra32, null);
            entry.Mask = mask;
            entry.Revision = layer.Revision;
            mask.TakeDirty();
            dirty = new MaskRect(0, 0, p, p);
        }
        else
        {
            dirty = mask.TakeDirty();
        }
        if (!dirty.IsEmpty)
        {
            var c = layer.Color;
            var pixels = new int[dirty.Width * dirty.Height];
            for (var y = dirty.Y0; y < dirty.Y1; y++)
            {
                for (var x = dirty.X0; x < dirty.X1; x++)
                {
                    // A layer switched off (T7-7) is drawn faint: it is kept, but not in the job.
                    var a = layer.CoverageAt(y * p + x) * (layer.IsOn ? 140 : 50) / 255;
                    pixels[(y - dirty.Y0) * dirty.Width + x - dirty.X0] = (a << 24) | (c.R * a / 255 << 16) | (c.G * a / 255 << 8) | (c.B * a / 255);
                }
            }
            entry.Bitmap.WritePixels(new Int32Rect(dirty.X0, dirty.Y0, dirty.Width, dirty.Height), pixels, dirty.Width * 4, 0);
        }
        return entry.Bitmap;
    }

    /// <summary>The brush's size as a ring round the pointer, while a brush is picked and the pointer is on the tile.</summary>
    private void DrawRing()
    {
        using var dc = _ring.RenderOpen();
        if (!IsBrush || _hover is not { } at || ActualWidth <= 0)
            return;
        var r = Math.Max(2, BrushSize / 2 * Scale);
        dc.DrawEllipse(null, RingOuter, at, r, r);
        dc.DrawEllipse(null, RingInner, at, r, r);
    }

    /// <summary>Shows the ring at a point in the view (the UI check draws it without a mouse).</summary>
    public void ShowRingAt(Point at)
    {
        _hover = at;
        DrawRing();
    }

    private CleanupTabViewModel? Tab => DataContext as CleanupTabViewModel;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (IsBrush)
        {
            // A brush paints; right-drag moves the tile.
            var texel = ToTexels(e.GetPosition(this));
            if (Tab?.BeginStroke(texel.X, texel.Y) == true)
            {
                _painting = true;
                CaptureMouse();
                InvalidateVisual();
            }
            e.Handled = true;
            return;
        }
        _down = e.GetPosition(this);
        _last = _down.Value;
        _dragged = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at = e.GetPosition(this);
        _hover = at;
        if (_painting)
        {
            var texel = ToTexels(at);
            Tab?.StrokeTo(texel.X, texel.Y);
            InvalidateVisual();
            return;
        }
        if (_rightDown is not null && e.RightButton == MouseButtonState.Pressed)
        {
            _pan += at - _rightLast;
            _rightLast = at;
            ClampPan();
            InvalidateVisual();
            return;
        }
        if (IsBrush)
            DrawRing();
        if (_down is not { } down || e.LeftButton != MouseButtonState.Pressed)
            return;
        if (!_dragged && (at - down).Length < 4)
            return;
        _dragged = true;
        Cursor = Cursors.SizeAll;
        _pan += at - _last;
        _last = at;
        ClampPan();
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (!IsBrush || _painting)
            return;
        _rightDown = _rightLast = e.GetPosition(this);
        CaptureMouse();
        Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (_rightDown is null)
            return;
        _rightDown = null;
        ReleaseMouseCapture();
        Cursor = IsBrush ? Cursors.Cross : Cursors.Hand;
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        DrawRing();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_painting)
        {
            // The stroke ends however the capture went (a window switch, a dialog).
            _painting = false;
            Tab?.EndStroke();
            InvalidateVisual();
        }
        _rightDown = null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_painting)
        {
            _painting = false;
            Tab?.EndStroke();
            ReleaseMouseCapture();
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        ReleaseMouseCapture();
        Cursor = IsBrush ? Cursors.Cross : Cursors.Hand;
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

    private static void OnLayersChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (TileView)d;
        foreach (var layer in (e.OldValue as IEnumerable)?.OfType<CleanupMaskLayer>() ?? [])
            layer.PropertyChanged -= view.OnItemChanged;
        foreach (var layer in (e.NewValue as IEnumerable)?.OfType<CleanupMaskLayer>() ?? [])
            layer.PropertyChanged += view.OnItemChanged;
        view._bitmaps.Clear();
    }

    private static void OnBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (TileView)d;
        view.Cursor = view.IsBrush ? Cursors.Cross : Cursors.Hand;
        view.DrawRing();
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
