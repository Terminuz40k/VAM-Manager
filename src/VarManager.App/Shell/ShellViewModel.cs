using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Settings;

namespace VarManager.App.Shell;

/// <summary>
/// The main window: sidebar navigation, the selected section's content, the collapsible
/// detail pane and the status bar (docs/UI.md, "Window layout").
/// </summary>
public sealed class ShellViewModel : ObservableObject
{
    public const double MinDetailPaneWidth = 240;
    public const double MaxDetailPaneWidth = 640;

    /// <summary>The page header's label for the shared screens pinned to the bottom of the sidebar (U2-2).</summary>
    public const string BottomArea = "Var Manager";

    private readonly UiState _ui;
    private SectionViewModel _selectedSection;
    private bool _isDetailPaneOpen;
    private double _detailPaneWidth;
    private string _statusText;
    private readonly List<SectionViewModel> _all;

    /// <param name="planned">
    /// U1-3: planned features to list greyed out (normally <see cref="PlannedMenu.Items"/>); null
    /// lists none. A planned item that isn't enabled also keeps a section with its key out of the menu.
    /// </param>
    public ShellViewModel(IEnumerable<SectionViewModel> sections, UiState ui, string statusText, ScanStatusViewModel? scan = null, LibraryStatusViewModel? library = null, IEnumerable<PlannedMenuItem>? planned = null)
    {
        _ui = ui;
        Scan = scan;
        Library = library ?? new LibraryStatusViewModel();
        var waiting = (planned ?? []).Where(p => !p.Enabled).ToList();
        var all = sections
            .Where(s => !waiting.Any(p => string.Equals(p.Id, s.Key, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (all.Count == 0)
            throw new ArgumentException("The shell needs at least one section.", nameof(sections));
        _all = all;

        // U1-1: the layout decides where each section sits. Shared screens (and anything a
        // section pins itself) go to the bottom; a section the layout doesn't know joins the
        // first group, so every screen stays reachable. U1-3: where a key has no section yet,
        // its planned entry takes the place; planned entries the layout doesn't list go last
        // in their group.
        var bottomKeys = SidebarLayout.Bottom;
        var bottom = all.Where(s => s.IsPinnedToBottom || Contains(bottomKeys, s.Key))
            .OrderBy(s => IndexOf(bottomKeys, s.Key)).ToList();
        var placed = new HashSet<SectionViewModel>(bottom);
        var placedPlanned = new HashSet<PlannedMenuItem>();
        var groups = new List<(SidebarGroupDefinition Definition, List<object> Entries)>();
        foreach (var definition in SidebarLayout.Groups)
        {
            var entries = new List<object>();
            foreach (var key in definition.SectionKeys)
            {
                if (all.FirstOrDefault(s => !placed.Contains(s) && string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)) is { } section)
                {
                    placed.Add(section);
                    entries.Add(section);
                }
                else if (waiting.FirstOrDefault(p => !placedPlanned.Contains(p) && InGroup(p, definition) && string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase)) is { } item)
                {
                    placedPlanned.Add(item);
                    entries.Add(new PlannedMenuEntryViewModel(item));
                }
            }
            foreach (var item in waiting.Where(p => !placedPlanned.Contains(p) && InGroup(p, definition)))
            {
                placedPlanned.Add(item);
                entries.Add(new PlannedMenuEntryViewModel(item));
            }
            groups.Add((definition, entries));
        }
        groups[0].Entries.AddRange(all.Where(s => !placed.Contains(s)));
        // U2-2: the page header's small label is the area the screen sits in; the shared screens at the bottom say the app's name.
        foreach (var (definition, entries) in groups)
            foreach (var section in entries.OfType<SectionViewModel>())
                section.Area = definition.Title;
        foreach (var section in bottom)
            section.Area = BottomArea;

        Groups = new ReadOnlyObservableCollection<SidebarGroupViewModel>(new(groups
            .Where(g => g.Entries.Count > 0)
            .Select(g => new SidebarGroupViewModel(g.Definition, g.Entries, ui))
            .ToList()));
        TopSections = new ReadOnlyObservableCollection<SectionViewModel>(new(Groups.SelectMany(g => g.Sections).ToList()));
        BottomSections = new ReadOnlyObservableCollection<SectionViewModel>(new(bottom));

        _selectedSection = all.FirstOrDefault(s => s.Key == ui.LastSection)
            ?? TopSections.FirstOrDefault()
            ?? all[0];
        _selectedSection.IsSelected = true;
        foreach (var section in all)
        {
            section.PropertyChanged += OnSectionPropertyChanged;
            section.NavigateRequested += (_, key) =>
            {
                if (all.FirstOrDefault(s => s.Key == key) is { } target)
                    SelectedSection = target;
            };
        }

        // U2-4: one detail pane state for every screen: the last chosen tab is remembered in the UI state.
        DetailPane = new Sections.DetailPaneState(ui);
        foreach (var section in all)
            section.DetailPane = DetailPane;

        _isDetailPaneOpen = !ui.DetailPaneCollapsed;
        _detailPaneWidth = ClampWidth(ui.DetailPaneWidth);
        ApplyDetailPaneStart(null, _selectedSection);
        _statusText = statusText;

        ToggleDetailPaneCommand = new RelayCommand(() => IsDetailPaneOpen = !IsDetailPaneOpen);
        OpenInboxFolderSettingCommand = new RelayCommand(OpenInboxFolderSetting);
        TrackSelection(null, _selectedSection);
        _selectedSection.OnActivated();
    }

    /// <summary>The sidebar's areas (U1-1), in menu order; areas with neither a section nor a planned entry are left out.</summary>
    public ReadOnlyObservableCollection<SidebarGroupViewModel> Groups { get; }

    /// <summary>Every section in the groups, in menu order.</summary>
    public ReadOnlyObservableCollection<SectionViewModel> TopSections { get; }

    public ReadOnlyObservableCollection<SectionViewModel> BottomSections { get; }

    public ICommand ToggleDetailPaneCommand { get; }

    /// <summary>U2-4: the detail pane's chosen tab and the preview enlarged over the window.</summary>
    public Sections.DetailPaneState DetailPane { get; }

    /// <summary>Scan status and Refresh in the status bar; null in tests that don't need it.</summary>
    public ScanStatusViewModel? Scan { get; }

    /// <summary>Library totals, selection and the VaM indicator in the status bar.</summary>
    public LibraryStatusViewModel Library { get; }

    public SectionViewModel SelectedSection
    {
        get => _selectedSection;
        set
        {
            var previous = _selectedSection;
            if (!SetProperty(ref _selectedSection, value))
                return;

            previous.IsSelected = false;
            value.IsSelected = true;
            ApplyDetailPaneStart(previous, value);
            _ui.LastSection = value.Key;
            TrackSelection(previous, value);
            value.OnActivated();
        }
    }

    private bool? _paneBeforeClosedStart;

    /// <summary>
    /// U3-2: a screen that starts with the detail pane closed (Texture Studio) closes it without changing what is saved, and the pane is as
    /// the user had it when the screen is left. Opening it on that screen is the user's choice and is remembered again on leaving.
    /// </summary>
    private void ApplyDetailPaneStart(SectionViewModel? previous, SectionViewModel next)
    {
        if (previous is { StartsWithDetailPaneClosed: true } && !next.StartsWithDetailPaneClosed && _paneBeforeClosedStart is { } was)
        {
            _paneBeforeClosedStart = null;
            IsDetailPaneOpen = was;
        }
        if (next.StartsWithDetailPaneClosed && _paneBeforeClosedStart is null)
        {
            _paneBeforeClosedStart = _isDetailPaneOpen;
            if (_isDetailPaneOpen)
            {
                _isDetailPaneOpen = false;
                OnPropertyChanged(nameof(IsDetailPaneOpen));
                OnPropertyChanged(nameof(DetailPaneColumnWidth));
            }
        }
    }

    public bool IsDetailPaneOpen
    {
        get => _isDetailPaneOpen;
        set
        {
            if (!SetProperty(ref _isDetailPaneOpen, value))
                return;

            _ui.DetailPaneCollapsed = !value;
            OnPropertyChanged(nameof(DetailPaneColumnWidth));
        }
    }

    public double DetailPaneWidth
    {
        get => _detailPaneWidth;
        private set
        {
            if (SetProperty(ref _detailPaneWidth, value))
                _ui.DetailPaneWidth = value;
        }
    }

    /// <summary>
    /// Bound two-way to the detail pane's column, so dragging the splitter updates the width
    /// and collapsing the pane shrinks the column to zero without losing the remembered width.
    /// </summary>
    public GridLength DetailPaneColumnWidth
    {
        get => IsDetailPaneOpen ? new GridLength(DetailPaneWidth) : new GridLength(0);
        set
        {
            if (IsDetailPaneOpen && value.IsAbsolute && value.Value > 0)
                DetailPaneWidth = ClampWidth(value.Value);
            OnPropertyChanged();
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>U2-5: the open screen's notice, as a toast at the bottom right.</summary>
    public ToastViewModel Toast { get; } = new();

    /// <summary>U2-5: stages .var files dropped onto the window as copies into the inbox; set by the app. Null ignores drops.</summary>
    public FileDropHandler? FileDrop { get; set; }

    /// <summary>Opens Settings with the Inbox folder field focused (the notice when a drop finds no Inbox folder).</summary>
    public ICommand OpenInboxFolderSettingCommand { get; }

    /// <summary>
    /// U2-5: files dropped onto the window. .var files are staged as copies into the inbox (nothing touches the disk
    /// before Apply) and the Inbox opens with the staged notice and its Apply button; anything else is named as ignored.
    /// Without an Inbox folder the open screen's notice asks for one, with a button to Settings.
    /// </summary>
    /// <param name="move">U2-6: Shift was held: move the files into the inbox instead of copying them.</param>
    public void DropFiles(IReadOnlyList<string> paths, bool move = false)
    {
        if (FileDrop is null || paths.Count == 0)
            return;
        var result = FileDrop.Drop(paths, move);
        if (result.Notice.Length == 0)
            return;
        if (result.NeedsInboxFolder)
        {
            SelectedSection.ShowNotice(result.Notice,
                new NoticeAction("Open Settings", OpenInboxFolderSettingCommand, "Open Settings at the Inbox folder"), result.IsError);
            return;
        }
        if (result.Staged > 0 && Find(Sections.InboxSectionViewModel.SectionKey) is { } inbox)
            SelectedSection = inbox;
        SelectedSection.ShowNotice(result.Notice, isError: result.IsError);
    }

    private void OpenInboxFolderSetting()
    {
        if (Find(Sections.SettingsSectionViewModel.SectionKey) is not Sections.SettingsSectionViewModel settings)
            return;
        // The notice that asked is done with once Settings opens.
        SelectedSection.DismissNotice();
        SelectedSection = settings;
        settings.FocusFolder(FolderField.InboxFolder);
    }

    private SectionViewModel? Find(string key) =>
        _all.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    private void OnSectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The sidebar's radio buttons set IsSelected directly; follow them.
        if (e.PropertyName == nameof(SectionViewModel.IsSelected) && sender is SectionViewModel { IsSelected: true } section)
            SelectedSection = section;
    }

    /// <summary>The status bar shows the selection of the open section, and nothing for sections without one.</summary>
    private void TrackSelection(SectionViewModel? previous, SectionViewModel current)
    {
        if (previous is ISelectionSource old)
            old.SelectionChanged -= OnSelectionChanged;
        if (current is ISelectionSource source)
            source.SelectionChanged += OnSelectionChanged;
        OnSelectionChanged(current, EventArgs.Empty);
        Toast.Section = current;
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (sender is ISelectionSource source)
            Library.SetSelection(source.SelectedCount, source.SelectedSize);
        else
            Library.SetSelection(0, 0);
    }

    private static bool InGroup(PlannedMenuItem item, SidebarGroupDefinition group) =>
        string.Equals(item.Group, group.Key, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(IReadOnlyList<string> keys, string key) => IndexOf(keys, key) < keys.Count;

    /// <summary>Position of a key in a list, or the list's length when it isn't there (sorts last).</summary>
    private static int IndexOf(IReadOnlyList<string> keys, string key)
    {
        for (var i = 0; i < keys.Count; i++)
            if (string.Equals(keys[i], key, StringComparison.OrdinalIgnoreCase))
                return i;
        return keys.Count;
    }

    private static double ClampWidth(double width) =>
        double.IsFinite(width) ? Math.Clamp(width, MinDetailPaneWidth, MaxDetailPaneWidth) : UiState.DefaultDetailPaneWidth;
}
