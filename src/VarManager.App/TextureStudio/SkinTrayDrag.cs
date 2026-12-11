using System.Windows;
using System.Windows.Input;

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
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(Format, item), DragDropEffects.Copy);
    }
}
