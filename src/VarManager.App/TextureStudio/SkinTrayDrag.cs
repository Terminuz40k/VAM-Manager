using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Dragging a map out of the Skin Builder's tray (T13-3): <c>studio:SkinTrayDrag.Item="{Binding}"</c> on an
/// element starts a drag of that tray map. The data is the app's own format, so it can only be dropped
/// on a slot of the grid; no file is moved or copied.
/// </summary>
public static class SkinTrayDrag
{
    public const string Format = "VarManager.SkinTrayItem";

    public static readonly DependencyProperty ItemProperty = DependencyProperty.RegisterAttached(
        "Item", typeof(SkinTrayItemViewModel), typeof(SkinTrayDrag), new PropertyMetadata(null, OnItemChanged));

    private static Point _start;
    private static object? _pressed;

    public static SkinTrayItemViewModel? GetItem(DependencyObject element) => (SkinTrayItemViewModel?)element.GetValue(ItemProperty);

    public static void SetItem(DependencyObject element, SkinTrayItemViewModel? value) => element.SetValue(ItemProperty, value);

    /// <summary>True when a tray map is being dragged: the window's own file drop (U2-5) leaves it to the slots.</summary>
    public static bool IsTrayMap(IDataObject data) => data.GetDataPresent(Format);

    /// <summary>The dragged tray map, or null for anything else.</summary>
    public static SkinTrayItemViewModel? From(IDataObject data) => IsTrayMap(data) ? data.GetData(Format) as SkinTrayItemViewModel : null;

    private static void OnItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
            return;
        element.MouseLeftButtonDown -= OnPressed;
        element.MouseMove -= OnMoved;
        if (e.NewValue is null)
            return;
        // The bubbling event: a press on the kind picker or the cross is theirs and never starts a drag.
        element.MouseLeftButtonDown += OnPressed;
        element.MouseMove += OnMoved;
    }

    private static void OnPressed(object sender, MouseButtonEventArgs e)
    {
        _pressed = sender;
        _start = e.GetPosition(null);
    }

    private static void OnMoved(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pressed = null;
            return;
        }
        if (_pressed != sender || GetItem((DependencyObject)sender) is not { } item)
            return;
        var moved = e.GetPosition(null) - _start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _pressed = null;
        // The sent maps and the slots share one scrolling column: while a map is dragged near its top or bottom edge, the column scrolls.
        var scroll = ScrollerOf((DependencyObject)sender);
        var timer = scroll is null ? null : new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (_, _) => AutoScroll(scroll), Dispatcher.CurrentDispatcher);
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(Format, item), DragDropEffects.Copy);
        }
        finally
        {
            timer?.Stop();
        }
    }

    /// <summary>How near the top or bottom edge of the column the pointer scrolls it, in pixels.</summary>
    public const double EdgeZone = 44;

    /// <summary>How far the column scrolls for a pointer at <paramref name="y"/> in a column <paramref name="height"/> high: up (negative) near the top, down near the bottom, 0 elsewhere.</summary>
    public static double ScrollStep(double y, double height)
    {
        if (height <= 2 * EdgeZone)
            return 0;
        if (y >= 0 && y < EdgeZone)
            return -Math.Ceiling(4 + (EdgeZone - y) / 3);
        if (y > height - EdgeZone && y <= height)
            return Math.Ceiling(4 + (y - (height - EdgeZone)) / 3);
        return 0;
    }

    private static ScrollViewer? ScrollerOf(DependencyObject from)
    {
        for (var node = from; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollViewer { ScrollableHeight: > 0 } scroll)
                return scroll;
        }
        return null;
    }

    private static void AutoScroll(ScrollViewer scroll)
    {
        if (!GetCursorPos(out var cursor) || !scroll.IsVisible)
            return;
        var at = scroll.PointFromScreen(new Point(cursor.X, cursor.Y));
        if (at.X < 0 || at.X > scroll.ActualWidth)
            return;
        if (ScrollStep(at.Y, scroll.ActualHeight) is not 0 and var step)
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + step);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);
}
