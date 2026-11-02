namespace VarManager.App.Shell;

/// <summary>A section with a selection; the status bar shows its count and size while the section is open.</summary>
public interface ISelectionSource
{
    int SelectedCount { get; }

    long SelectedSize { get; }

    event EventHandler? SelectionChanged;
}
