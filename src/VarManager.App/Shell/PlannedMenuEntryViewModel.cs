using VarManager.App.Mvvm;

namespace VarManager.App.Shell;

/// <summary>
/// A greyed-out sidebar entry for a planned feature (U1-3). It has no command and can't be
/// selected or focused; hovering it shows "Planned · phase".
/// </summary>
public sealed class PlannedMenuEntryViewModel : ObservableObject
{
    public PlannedMenuEntryViewModel(PlannedMenuItem item)
    {
        Key = item.Id;
        Title = item.Title;
        Glyph = item.GlyphText;
        Phase = item.Phase;
        ToolTip = string.IsNullOrWhiteSpace(item.Note)
            ? $"Planned · {item.Phase}"
            : $"Planned · {item.Phase}\n{item.Note}";
    }

    public string Key { get; }

    public string Title { get; }

    public string Glyph { get; }

    public string Phase { get; }

    public string ToolTip { get; }

    /// <summary>Always false: a planned entry can't be opened.</summary>
    public bool CanOpen => false;
}
