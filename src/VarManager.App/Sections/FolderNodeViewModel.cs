using VarManager.App.Mvvm;

namespace VarManager.App.Sections;

/// <summary>
/// One node in the Library's folder tree: "All packages", AddonPackages itself, or a subfolder
/// of it. <see cref="Path"/> is relative to AddonPackages ("" for AddonPackages, null for All
/// packages); <see cref="Count"/> includes the packages in every subfolder below.
/// </summary>
public sealed class FolderNodeViewModel : ObservableObject
{
    private readonly Action<FolderNodeViewModel> _selected;
    private bool _isSelected;
    private bool _isExpanded;

    public FolderNodeViewModel(string name, string? path, Action<FolderNodeViewModel> selected)
    {
        Name = name;
        Path = path;
        _selected = selected;
    }

    public string Name { get; }

    public string? Path { get; }

    public int Count { get; set; }

    public string CountText => Count.ToString("N0");

    public List<FolderNodeViewModel> Children { get; } = [];

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value)
                _selected(this);
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>Sets the selection mark without telling the owner, for restoring the remembered folder.</summary>
    internal void MarkSelected()
    {
        _isSelected = true;
        OnPropertyChanged(nameof(IsSelected));
    }
}
