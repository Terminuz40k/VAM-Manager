using System.Collections.ObjectModel;
using System.ComponentModel;
using VarManager.App.Mvvm;
using VarManager.Core.Settings;

namespace VarManager.App.Shell;

/// <summary>
/// A collapsible area of the sidebar (U1-1). Collapsing is remembered in settings.json by the
/// group's key. While collapsed, the header shows when the open section is inside it.
/// Its entries are sections and, for features not built yet, greyed planned entries (U1-3).
/// </summary>
public sealed class SidebarGroupViewModel : ObservableObject
{
    private readonly UiState _ui;
    private bool _isExpanded;

    public SidebarGroupViewModel(SidebarGroupDefinition definition, IEnumerable<SectionViewModel> sections, UiState ui)
        : this(definition, sections.Cast<object>(), ui)
    {
    }

    /// <param name="entries">Sections and planned entries, in menu order.</param>
    public SidebarGroupViewModel(SidebarGroupDefinition definition, IEnumerable<object> entries, UiState ui)
    {
        _ui = ui;
        Key = definition.Key;
        Title = definition.Title;
        var list = entries.Where(e => e is SectionViewModel or PlannedMenuEntryViewModel).ToList();
        Entries = new ReadOnlyObservableCollection<object>(new(list));
        Sections = new ReadOnlyObservableCollection<SectionViewModel>(new(list.OfType<SectionViewModel>().ToList()));
        Planned = new ReadOnlyObservableCollection<PlannedMenuEntryViewModel>(new(list.OfType<PlannedMenuEntryViewModel>().ToList()));
        _isExpanded = ui.CollapsedSidebarGroups?.Contains(Key, StringComparer.OrdinalIgnoreCase) != true;
        foreach (var section in Sections)
            section.PropertyChanged += OnSectionPropertyChanged;
    }

    public string Key { get; }

    public string Title { get; }

    /// <summary>The sections that can be opened, in menu order.</summary>
    public ReadOnlyObservableCollection<SectionViewModel> Sections { get; }

    /// <summary>Greyed entries for planned features (U1-3), in menu order.</summary>
    public ReadOnlyObservableCollection<PlannedMenuEntryViewModel> Planned { get; }

    /// <summary>What the sidebar lists: sections and planned entries, in menu order.</summary>
    public ReadOnlyObservableCollection<object> Entries { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value))
                return;

            var collapsed = _ui.CollapsedSidebarGroups ??= [];
            collapsed.RemoveAll(k => string.Equals(k, Key, StringComparison.OrdinalIgnoreCase));
            if (!value)
                collapsed.Add(Key);
            OnPropertyChanged(nameof(ShowsHiddenSelection));
        }
    }

    public bool ContainsSelection => Sections.Any(s => s.IsSelected);

    /// <summary>True while collapsed with the open section inside, so the header can mark it.</summary>
    public bool ShowsHiddenSelection => !IsExpanded && ContainsSelection;

    private void OnSectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SectionViewModel.IsSelected))
            return;
        OnPropertyChanged(nameof(ContainsSelection));
        OnPropertyChanged(nameof(ShowsHiddenSelection));
    }
}
