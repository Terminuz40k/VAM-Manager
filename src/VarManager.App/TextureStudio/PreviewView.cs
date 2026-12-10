using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The preview surface (T9-3) over a <see cref="StudioPreviewViewModel"/> (its DataContext): the
/// rendered before and after side by side at the split, the light marker in Relit, or the seam strip.
/// Left-drag moves the split (anywhere in Before / after; by its handle at the bottom in Relit) or the
/// light (Relit: a drag, never a click, so the first click of a double-click leaves it where it was);
/// the wheel zooms about the pointer, right-drag pans, double-click shows the whole tile again. The
/// seam strip fills the panel's width and scrolls with the wheel or a drag. It tells the view model
/// its size in device pixels, so renders are never larger than the screen.
/// </summary>
public sealed class PreviewView : FrameworkElement
{
    private static readonly Pen SplitPen = Frozen(new Pen(Brushes.White, 1.5));
    private static readonly Pen SplitHalo = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 3.5));
    private static readonly Brush LightFill = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4F)));
    private static readonly Pen GuidePen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)), 1.25) { DashStyle = DashStyles.Dash });
    private static readonly Pen GuideOutline = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), 3.5));
    private static readonly Brush LabelBack = Frozen(new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0)));

    /// <summary>In Relit, a press this many pixels from the split handle drags the split.</summary>
    private const double HandleGrab = 10;

    /// <summary>A light drag starts once the pointer has moved this far, so a click never moves the light.</summary>
    private const double DragStart = 3;

    private Point _pressed;
    private double _stripOffset;

    private StudioPreviewViewModel? _model;
    private Drag _drag;
    private Point _last;

    private enum Drag
    {
        None,
        Split,
        LightPending,
        Light,
        Pan,
        Strip,
    }

    public PreviewView()
    {
        Focusable = true;
        ClipToBounds = true;
        DataContextChanged += (_, e) => Attach(e.NewValue as StudioPreviewViewModel);
        SizeChanged += (_, _) => ReportSize();
    }

    private void Attach(StudioPreviewViewModel? model)
    {
        if (_model is not null)
            _model.PropertyChanged -= OnModelChanged;
        _model = model;
        if (_model is not null)
            _model.PropertyChanged += OnModelChanged;
        ReportSize();
        InvalidateVisual();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StudioPreviewViewModel.Before) or nameof(StudioPreviewViewModel.After) or nameof(StudioPreviewViewModel.Mode))
            UpdateScaling();
        InvalidateVisual();
    }

    /// <summary>Texels stay sharp squares when a crop is shown larger than it was rendered (zoomed in past 1:1).</summary>
    private void UpdateScaling()
    {
        if ((_model?.After ?? _model?.Before) is not { } shown)
            return;
        if (_model!.IsSeamStrip)
        {
            // A sheet with text: smooth scaling, never square pixels.
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        var enlarged = shown.PixelWidth < Square().Width * dpi.DpiScaleX - 1;
        RenderOptions.SetBitmapScalingMode(this, enlarged ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
    }

    /// <summary>The square the tile is drawn in: as large as fits, centred.</summary>
    private Rect Square()
    {
        var side = Math.Max(1, Math.Min(ActualWidth, ActualHeight));
        return new Rect((ActualWidth - side) / 2, (ActualHeight - side) / 2, side, side);
    }

    private void ReportSize()
    {
        if (_model is null || ActualWidth <= 0 || ActualHeight <= 0)
            return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var side = Square().Width;
        var pixels = (int)Math.Ceiling(side * Math.Max(dpi.DpiScaleX, dpi.DpiScaleY));
        _model.SetViewSize(pixels, pixels);
    }

    protected override void OnRender(DrawingContext dc)
    {
        // The panel behind the tile is UI chrome: its colour comes from the theme (U2-1). The overlays
        // below are drawn on the texture itself and keep their own colours, so they show on any skin.
        var backdrop = TryFindResource("ImageBackdropBrush") as Brush ?? Brushes.Transparent;
        dc.DrawRectangle(backdrop, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_model is null)
            return;
        if (_model.IsSeamStrip)
        {
            if (StripRect() is { } rect)
            {
                dc.DrawImage(_model.After!, rect);
            }
            return;
        }

        var square = Square();
        BitmapSource? before = _model.Before, after = _model.After;
        if (before is not null && after is not null)
        {
            var x = square.X + square.Width * _model.Split;
            dc.PushClip(new RectangleGeometry(new Rect(square.X, square.Y, x - square.X, square.Height)));
            dc.DrawImage(before, square);
            dc.Pop();
            dc.PushClip(new RectangleGeometry(new Rect(x, square.Y, square.Right - x, square.Height)));
            dc.DrawImage(after, square);
            dc.Pop();
            dc.DrawLine(SplitHalo, new Point(x, square.Top), new Point(x, square.Bottom));
            dc.DrawLine(SplitPen, new Point(x, square.Top), new Point(x, square.Bottom));
            dc.DrawEllipse(Brushes.White, SplitHalo, Handle(square), 5, 5);
            Label(dc, "Before", new Point(square.X + 6, square.Y + 6), false);
            Label(dc, "After", new Point(square.Right - 6, square.Y + 6), true);
        }
        else if ((after ?? before) is { } only)
        {
            dc.DrawImage(only, square);
            Label(dc, after is null ? "Before" : "After", new Point(square.X + 6, square.Y + 6), false);
        }

        if (_model.IsRelit && (before ?? after) is not null)
        {
            // The light: towards the edge is lower. A dashed line from the middle shows where it comes from.
            var centre = new Point(square.X + square.Width / 2, square.Y + square.Height / 2);
            var r = (90 - _model.LightElevation) / (90 - StudioPreviewViewModel.MinElevation) * square.Width / 2;
            var a = _model.LightAzimuth * Math.PI / 180;
            var light = new Point(centre.X + r * Math.Cos(a), centre.Y - r * Math.Sin(a));
            dc.DrawLine(GuideOutline, centre, light);
            dc.DrawLine(GuidePen, centre, light);
            dc.DrawEllipse(Brushes.White, SplitHalo, centre, 2.5, 2.5);
            dc.DrawEllipse(LightFill, SplitHalo, light, 7, 7);
        }
    }

    /// <summary>The split handle: in the middle in Before / after; at the bottom in Relit, out of the way of the light's centre.</summary>
    private Point Handle(Rect square)
    {
        var x = square.X + square.Width * (_model?.Split ?? 0.5);
        return _model?.IsRelit == true ? new Point(x, square.Bottom - 16) : new Point(x, square.Y + square.Height / 2);
    }

    /// <summary>Where the seam strip is drawn: the panel's full width (scaled up or down), scrolled by <see cref="_stripOffset"/>.</summary>
    private Rect? StripRect()
    {
        if (_model?.After is not { } strip || ActualWidth <= 0)
            return null;
        var scale = ActualWidth / strip.PixelWidth;
        var h = strip.PixelHeight * scale;
        if (h <= ActualHeight)
        {
            _stripOffset = 0;
            return new Rect(0, (ActualHeight - h) / 2, ActualWidth, h);
        }
        _stripOffset = Math.Clamp(_stripOffset, 0, h - ActualHeight);
        return new Rect(0, -_stripOffset, ActualWidth, h);
    }

    private void Label(DrawingContext dc, string text, Point at, bool alignRight)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var x = alignRight ? at.X - formatted.Width - 8 : at.X;
        dc.DrawRoundedRectangle(LabelBack, null, new Rect(x, at.Y, formatted.Width + 8, formatted.Height + 2), 3, 3);
        dc.DrawText(formatted, new Point(x + 4, at.Y + 1));
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (_model is null)
            return;
        Focus();
        var p = e.GetPosition(this);
        if (_model.IsSeamStrip)
        {
            if (e.ChangedButton is MouseButton.Left or MouseButton.Right or MouseButton.Middle)
            {
                _drag = Drag.Strip;
                _last = p;
                CaptureMouse();
                e.Handled = true;
            }
            return;
        }
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            _model.ResetView();
            e.Handled = true;
            return;
        }
        var square = Square();
        var both = _model.Before is not null && _model.After is not null;
        var onHandle = both && (p - Handle(square)).Length <= HandleGrab;
        _drag = e.ChangedButton switch
        {
            MouseButton.Left when _model.IsRelit && !onHandle => Drag.LightPending,
            MouseButton.Left when both => Drag.Split,
            MouseButton.Right or MouseButton.Middle => Drag.Pan,
            _ => Drag.None,
        };
        if (_drag == Drag.None)
            return;
        _last = p;
        _pressed = p;
        CaptureMouse();
        if (_drag != Drag.LightPending)
            Apply(p);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag == Drag.None || _model is null)
            return;
        var p = e.GetPosition(this);
        if (_drag == Drag.LightPending)
        {
            if ((p - _pressed).Length < DragStart)
                return;
            _drag = Drag.Light;
        }
        Apply(p);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag == Drag.None)
            return;
        _drag = Drag.None;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drag = Drag.None;
    }

    private void Apply(Point p)
    {
        if (_model is null)
            return;
        var square = Square();
        switch (_drag)
        {
            case Drag.Split:
                _model.Split = (p.X - square.X) / square.Width;
                break;
            case Drag.Light:
                var dx = p.X - (square.X + square.Width / 2);
                var dy = (square.Y + square.Height / 2) - p.Y;
                var r = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / (square.Width / 2));
                var azimuth = Math.Atan2(dy, dx) * 180 / Math.PI;
                _model.SetLight(azimuth, 90 - r * (90 - StudioPreviewViewModel.MinElevation));
                break;
            case Drag.Pan:
                _model.Pan((p.X - _last.X) / square.Width, (p.Y - _last.Y) / square.Height);
                break;
            case Drag.Strip:
                _stripOffset -= p.Y - _last.Y;
                InvalidateVisual();
                break;
        }
        _last = p;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_model is null)
            return;
        if (_model.IsSeamStrip)
        {
            _stripOffset -= e.Delta / 120.0 * 60;
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        var square = Square();
        var p = e.GetPosition(this);
        var fx = Math.Clamp((p.X - square.X) / square.Width, 0, 1);
        var fy = Math.Clamp((p.Y - square.Y) / square.Height, 0, 1);
        _model.ZoomAt(e.Delta > 0 ? 1.25 : 0.8, fx, fy);
        e.Handled = true;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
