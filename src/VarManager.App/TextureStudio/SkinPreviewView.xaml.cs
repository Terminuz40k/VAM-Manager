using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The Skin Builder's 3D preview (T13-5) over a <see cref="SkinPreviewViewModel"/> (its DataContext).
/// Left-drag orbits (rendering at half size while dragging), the wheel zooms, and the view tells the
/// view model its size in device pixels so renders match the screen.
/// </summary>
public partial class SkinPreviewView : UserControl
{
    /// <summary>Degrees the figure turns per device-independent pixel dragged.</summary>
    private const double DegreesPerPixel = 0.4;

    /// <summary>The Face, Torso and Body buttons on the picture; the Skin Builder's page has them in the picture area's toolbar instead (U3-3).</summary>
    public static readonly DependencyProperty ShowsFrameButtonsProperty = DependencyProperty.Register(
        nameof(ShowsFrameButtons), typeof(bool), typeof(SkinPreviewView),
        new PropertyMetadata(true, (d, e) => ((SkinPreviewView)d).FrameButtons.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    public bool ShowsFrameButtons { get => (bool)GetValue(ShowsFrameButtonsProperty); set => SetValue(ShowsFrameButtonsProperty, value); }

    private Point _last;
    private bool _dragging;

    public SkinPreviewView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => ReportSize();
    }

    private SkinPreviewViewModel? Model => DataContext as SkinPreviewViewModel;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ReportSize();

    private void ReportSize()
    {
        if (Model is not { } model || Surface.ActualWidth < 1 || Surface.ActualHeight < 1)
            return;
        var dpi = VisualTreeHelper.GetDpi(this);
        model.SetViewport((int)Math.Round(Surface.ActualWidth * dpi.DpiScaleX), (int)Math.Round(Surface.ActualHeight * dpi.DpiScaleY));
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Model is null)
            return;
        _last = e.GetPosition(Surface);
        _dragging = Surface.CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || Model is not { } model)
            return;
        var position = e.GetPosition(Surface);
        var delta = position - _last;
        _last = position;
        model.Interactive = true;
        model.Orbit(-delta.X * DegreesPerPixel, delta.Y * DegreesPerPixel);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e) => Surface.ReleaseMouseCapture();

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        _dragging = false;
        if (Model is { } model)
            model.Interactive = false;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Model?.Zoom(Math.Pow(0.9, e.Delta / 120.0));
        e.Handled = true;
    }
}
