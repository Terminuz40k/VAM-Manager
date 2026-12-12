using System.Windows;
using System.Windows.Controls.Primitives;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Tells the sliders' view model when a drag in its view starts and ends (T13-4). The view model is the one the drag
/// started with: a view that is taken away in the middle of a drag may have lost its DataContext by then.
/// </summary>
public sealed class SkinDragSaver
{
    private SkinSlidersViewModel? _dragging;

    public SkinDragSaver(FrameworkElement view)
    {
        view.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => Start(view.DataContext as SkinSlidersViewModel)));
        view.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => End()));
        view.DataContextChanged += (_, _) => End();
        view.Unloaded += (_, _) => End();
    }

    private void Start(SkinSlidersViewModel? sliders)
    {
        End();
        _dragging = sliders;
        sliders?.BeginDrag();
    }

    private void End()
    {
        var sliders = _dragging;
        _dragging = null;
        sliders?.EndDrag();
    }
}
