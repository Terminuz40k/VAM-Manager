using System.Windows.Input;
using VarManager.App.Mvvm;

namespace VarManager.App.Shell;

/// <summary>
/// A sub-entry under a sidebar section (U1-2), such as the quick location filters under Looks.
/// Choosing it opens the section and applies the entry; it is highlighted while its section is
/// open and the entry is what the section shows.
/// </summary>
public sealed class SidebarSubEntryViewModel : ObservableObject
{
    private readonly SectionViewModel _owner;
    private readonly Func<bool> _isChosen;
    private readonly Action _choose;
    private readonly Func<bool>? _isVisible;
    private int _count;

    public SidebarSubEntryViewModel(SectionViewModel owner, string title, string toolTip, Func<bool> isChosen, Action choose, Func<bool>? isVisible = null)
    {
        _owner = owner;
        Title = title;
        ToolTip = toolTip;
        _isChosen = isChosen;
        _choose = choose;
        _isVisible = isVisible;
        ChooseCommand = new RelayCommand(Choose);
    }

    public string Title { get; }

    public string ToolTip { get; }

    /// <summary>How many items the entry shows; always displayed, zero included.</summary>
    public int Count
    {
        get => _count;
        set => SetProperty(ref _count, value);
    }

    /// <summary>Highlighted: the section is open and shows what this entry chooses.</summary>
    public bool IsActive => _owner.IsSelected && _isChosen();

    public bool IsVisible => _isVisible?.Invoke() ?? true;

    public ICommand ChooseCommand { get; }

    /// <summary>Applies the entry, then opens its section (the shell follows the section's IsSelected).</summary>
    public void Choose()
    {
        _choose();
        _owner.IsSelected = true;
        Refresh();
    }

    /// <summary>Re-reads the highlight and visibility, after the section's state changed.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsVisible));
    }
}
