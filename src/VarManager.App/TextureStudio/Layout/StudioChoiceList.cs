using System.Windows.Controls;
using System.Windows.Input;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>An entry of a <see cref="StudioChoiceList"/> that isn't a <see cref="StudioChoice"/> itself.</summary>
public interface IStudioSelectable
{
    bool IsSelected { get; set; }
}

/// <summary>A choice with an icon (U3-1): a tool tile on Cleanup.</summary>
/// <param name="Choice">The choice; exactly one of its group is selected (<see cref="StudioChoice.Group"/>).</param>
/// <param name="Glyph">The icon, a character of the theme's icon font.</param>
public sealed record StudioToolChoice(StudioChoice Choice, string Glyph) : IStudioSelectable
{
    public bool IsSelected { get => Choice.IsSelected; set => Choice.IsSelected = value; }
}

/// <summary>
/// Pick one of a few (U3-1): the joined choice control, the part strip and the tool tiles. One Tab stop; the
/// arrow keys move and pick, as a screen reader expects of a list. The view models keep exactly one entry
/// selected: the list only ever selects. It never clears one, so taking the list off the screen (which empties
/// it) or a Ctrl+click doesn't leave the group without a choice.
/// </summary>
public sealed class StudioChoiceList : ListBox
{
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (e.AddedItems.Count > 0)
            Select(e.AddedItems[0]);
        else if (e.RemovedItems.Count > 0 && e.RemovedItems[0] is { } removed && IsSelected(removed) && Items.Contains(removed))
            SelectedItem = removed;
    }

    private static void Select(object? item)
    {
        switch (item)
        {
            case StudioChoice choice: choice.IsSelected = true; break;
            case IStudioSelectable selectable: selectable.IsSelected = true; break;
        }
    }

    private static bool IsSelected(object item) => item switch
    {
        StudioChoice choice => choice.IsSelected,
        IStudioSelectable selectable => selectable.IsSelected,
        _ => false,
    };
}

/// <summary>
/// The spots found on a part (U3-1). Space ticks and unticks the selected spot, and a spot selected on the picture is
/// scrolled into sight.
/// </summary>
public sealed class StudioSpotList : ListBox
{
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (SelectedItem is { } spot && !IsKeyboardFocusWithin)
            ScrollIntoView(spot);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.OriginalSource is ListBoxItem && SelectedItem is CleanupCandidate spot)
        {
            spot.IsEnabled = !spot.IsEnabled;
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }
}
