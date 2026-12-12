using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The color picker's square (T13-4): saturation from left to right, value from bottom to top, over a picture of
/// the hue. Click or drag to pick, or use the arrow keys (with Shift: ten times as far). A drag raises the same
/// <see cref="Thumb"/> events as a slider's, so it is saved once, when it ends.
/// </summary>
public sealed class SkinColorSquare : FrameworkElement
{
    private const double KeyStep = 0.01;
    private const double RingRadius = 6;

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(ImageSource), typeof(SkinColorSquare),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SaturationProperty = DependencyProperty.Register(nameof(Saturation), typeof(double), typeof(SkinColorSquare),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(SkinColorSquare),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public SkinColorSquare()
    {
        Focusable = true;
        Cursor = Cursors.Cross;
    }

    /// <summary>The colors of the square, for the hue picked.</summary>
    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public double Saturation
    {
        get => (double)GetValue(SaturationProperty);
        set => SetValue(SaturationProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    protected override void OnRender(DrawingContext context)
    {
        var area = new Rect(RenderSize);
        if (Source is { } source)
            context.DrawImage(source, area);
        // A dark ring inside a light one shows on every color.
        var at = new Point(Math.Clamp(Saturation, 0, 1) * area.Width, (1 - Math.Clamp(Value, 0, 1)) * area.Height);
        context.PushClip(new RectangleGeometry(area));
        context.DrawEllipse(null, new Pen((Brush)FindResource("TextFillColorPrimaryBrush"), 2), at, RingRadius, RingRadius);
        context.DrawEllipse(null, new Pen((Brush)FindResource("SolidBackgroundFillColorBaseBrush"), 1.5), at, RingRadius - 1.75, RingRadius - 1.75);
        context.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (!CaptureMouse())
            return;
        RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        Pick(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured)
            Pick(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnLostMouseCapture(MouseEventArgs e) =>
        RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });

    private void Pick(Point point)
    {
        SetCurrentValue(SaturationProperty, Math.Clamp(point.X / ActualWidth, 0, 1));
        SetCurrentValue(ValueProperty, Math.Clamp(1 - point.Y / ActualHeight, 0, 1));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? KeyStep * 10 : KeyStep;
        switch (e.Key)
        {
            case Key.Left:
                SetCurrentValue(SaturationProperty, Math.Max(0, Saturation - step));
                break;
            case Key.Right:
                SetCurrentValue(SaturationProperty, Math.Min(1, Saturation + step));
                break;
            case Key.Down:
                SetCurrentValue(ValueProperty, Math.Max(0, Value - step));
                break;
            case Key.Up:
                SetCurrentValue(ValueProperty, Math.Min(1, Value + step));
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
