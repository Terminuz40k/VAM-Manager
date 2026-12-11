using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Selection;
using VarManager.App.Shell;
using VarManager.App.Thumbnails;
using VarManager.Core.Health;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Security;
using VarManager.Core.Settings;
using VarManager.Core.Shared;
using VarManager.Core.Sorting;
using VarManager.Core.Strip;
using VarManager.Core.User;

namespace VarManager.App.Sections;

/// <summary>
/// The Library section: every package in AddonPackages, the archive and the inbox as a sortable
/// grid or list with the shared selection model (docs/UI.md, "Library view"), searchable on
/// creator and package name and filterable by location, missing dependencies and unreadable.
/// In folder view a tree of the AddonPackages subfolders narrows the list to one folder. A full name that is in several places is one row (one per AddonPackages copy).
/// The Looks section is the same view over look packages only (D6-2).
/// </summary>
public sealed class LibrarySectionViewModel : SectionViewModel, ISelectionSource
{
    public const string SectionKey = "library";

    public const string LooksSectionKey = "looks";

    public const string CreatorColumn = "creator";
    public const string PackageColumn = "package";
    public const string VersionColumn = "version";
    public const string SizeColumn = "size";
    public const string FolderColumn = "folder";
    public const string LocationColumn = "location";
    public const string DependenciesColumn = "dependencies";
    public const string ArchiveColumn = "archive";
    public const string PresetColumn = "preset";
    public const string FavoriteColumn = "favorite";
    public const string RatingColumn = "rating";
    public const string NoteColumn = "note";
    public const string SecurityColumn = "security";
    public const string UsedByColumn = "usedby";
    /// <summary>U2-3: the type badge's column, sorted by the badge's text.</summary>
    public const string TypeColumn = "type";

    public const string GridMode = "grid";
    public const string ListMode = "list";
    public const double MinTileSize = 120;
    public const double MaxTileSize = 320;
    public const double DefaultTileSize = 170;

    /// <summary>Space between tiles, right and below each one.</summary>
    public const double TileGap = 12;

    /// <summary>U2-2: the summary cards' filters (<see cref="StatusFilter"/>).</summary>
    public const string HealthyFilter = "healthy";
    public const string NeedsReviewFilter = "review";

    /// <summary>U2-2: keys of the four summary cards, in order.</summary>
    public const string TotalCard = "total";
    public const string SizeCard = "size";
    public const string HealthyCard = "healthy";
    public const string NeedsReviewCard = "review";

    /// <summary>Below this width the four summary cards go two to a row (U2-2).</summary>
    public const double NarrowCardsWidth = 720;

    private static readonly StringComparer Text = StringComparer.OrdinalIgnoreCase;

    private readonly ListViewState _state;
    private readonly Func<string?> _addonPackagesRoot;
    private readonly Action<string>? _showInExplorer;
    private readonly Func<IndexRecord, ThumbnailViewModel>? _thumbnails;
    private readonly Func<IReadOnlyList<IndexRecord>, Task<string>>? _archive;
    private readonly Func<IReadOnlyList<IndexRecord>, Task<string>>? _enable;
    private readonly Func<IReadOnlyList<IndexRecord>, Task<string>>? _disable;
    private readonly Func<BulkGroup, bool, Task<string>>? _bulk;
    private bool _disabledOnly;
    private readonly Func<IndexRecord, LookVerdict>? _looks;
    private readonly Action<IReadOnlyList<IndexRecord>, LookOverride>? _setLook;
    private readonly string _noun;
    private readonly UserStore? _user;
    private bool _favoritesOnly;
    private bool _notesOnly;
    private NoteEditorViewModel? _noteEditor;
    private bool _bloatOnly;
    private RatingFilterOption? _ratingFilter;
    private string? _tagFilter;
    private string _tagInput = "";
    private IReadOnlyList<string> _allTags = [];
    private IReadOnlyList<NameFilterOption> _tagFilters = [NameFilterOption.Any];
    private IReadOnlyList<SelectionTagViewModel> _selectionTags = [];
    private string? _collectionFilter;
    private string _collectionInput = "";
    private IReadOnlyList<string> _allCollections = [];
    private IReadOnlyList<NameFilterOption> _collectionFilters = [NameFilterOption.Any];
    private IReadOnlyList<SelectionTagViewModel> _selectionCollections = [];
    private IReadOnlyList<MenuCommandItem> _addToCollectionItems = [];
    private bool _isStaging;
    private List<PackageRowViewModel> _all = [];
    private List<PackageRowViewModel> _sorted = [];
    private DependencyGraph _graph = new(new PackageIndex());
    private PackageIndex _index = new();
    private DependentsIndex _dependents = DependentsIndex.Empty;
    private IReadOnlyList<FolderNodeViewModel> _folderTree = [];
    private Dictionary<string, FolderNodeViewModel> _folderNodes = new(StringComparer.OrdinalIgnoreCase);
    private string _searchText = "";
    private bool _missingOnly;
    private bool _unreadableOnly;
    private ArchiveFilterOption? _archiveFilter;
    private SecurityFilterOption? _securityFilter;
    private IReadOnlyList<PackageRowViewModel> _rows = [];
    private Func<PackageRowViewModel, bool>? _filter;
    private string _summary = "No packages yet";
    private IReadOnlyList<TileRow> _tileRows = [];
    private double _gridWidth;
    private int _gridColumns = 1;
    private string? _statusFilter;
    private HashSet<string> _reviewKeys = new(StringComparer.OrdinalIgnoreCase);
    private double _cardsWidth;
    private int _cardColumns = 4;

    public LibrarySectionViewModel(
        ListViewState state,
        Func<string?> addonPackagesRoot,
        Action<string>? copyText = null,
        Action<string>? showInExplorer = null,
        Func<IndexRecord, ThumbnailViewModel>? thumbnails = null,
        Func<IReadOnlyList<IndexRecord>, Task<string>>? archive = null,
        Func<IReadOnlyList<IndexRecord>, Task<string>>? enable = null,
        Func<IndexRecord, LookVerdict>? looks = null,
        Action<IReadOnlyList<IndexRecord>, LookOverride>? setLook = null,
        bool looksOnly = false,
        UserStore? user = null,
        Func<IReadOnlyList<IndexRecord>, Task<string>>? disable = null,
        Func<BulkGroup, bool, Task<string>>? bulk = null)
        : base(looksOnly ? LooksSectionKey : SectionKey, looksOnly ? "Looks" : "Library", looksOnly ? "" : "")
    {
        Description = looksOnly
            ? "Packages with an appearance preset or a scene of a person: installed, kept or archived."
            : "Every package in AddonPackages, the archive and the inbox, one row per package.";
        _looks = looks;
        _setLook = setLook;
        LooksOnly = looksOnly && looks is not null;
        _noun = LooksOnly ? "looks" : "packages";
        if (LooksOnly)
            SubEntries = LocationEntries();
        _user = user;
        if (user is not null)
        {
            user.Changed += (_, ids) => OnUserChanged(ids);
            // U2-2: ignoring a problem in the health check takes its packages off the Needs review card.
            user.HealthIgnoredChanged += (_, _) => OnHealthIgnoredChanged();
            RefreshTags();
        }
        _state = state;
        _showInExplorer = showInExplorer;
        _addonPackagesRoot = addonPackagesRoot;
        _thumbnails = thumbnails;
        _archive = archive;
        _enable = enable;
        _disable = disable;
        _bulk = bulk;
        if (SortKey(_state.SortColumn) is null)
            _state.SortColumn = CreatorColumn;

        _state.TileSize = Math.Clamp(_state.TileSize ?? DefaultTileSize, MinTileSize, MaxTileSize);
        Selection.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(ShowAllCheckboxes));
            OnPropertyChanged(nameof(ArchiveButtonText));
            OnPropertyChanged(nameof(EnableButtonText));
            OnPropertyChanged(nameof(DisableButtonText));
            OnPropertyChanged(nameof(DeleteButtonText));
            OnPropertyChanged(nameof(KeepButtonText));
            OnPropertyChanged(nameof(StripCodeButtonText));
            OnPropertyChanged(nameof(SortButtonText));
            OnPropertyChanged(nameof(HideButtonText));
            OnPropertyChanged(nameof(MoveBackButtonText));
            OnPropertyChanged(nameof(SelectedCreator));
            OnPropertyChanged(nameof(HasSelectedCreator));
            OnPropertyChanged(nameof(DisableCreatorText));
            OnPropertyChanged(nameof(EnableCreatorText));
            OnPropertyChanged(nameof(EditNoteText));
            UpdateSelectionTags();
            UpdateSelectionCollections();
            UpdateDetail();
            // The editor above the list is for the packages it was opened on: a new selection (or a
            // filter that hides one of them) closes it, saving what was typed. Re-sorting doesn't.
            if (_noteEditor is { } editor && !SamePackages(editor.Rows, Selection.SelectedItems))
                CloseNoteEditor(save: true);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        };
        CopyNamesCommand = new RelayCommand(
            () => copyText?.Invoke(string.Join(Environment.NewLine, Selection.SelectedItems.Select(r => r.Record.FullName ?? Path.GetFileName(r.Path)))),
            () => Selection.HasSelection && copyText is not null);
        ShowInExplorerCommand = new RelayCommand(
            () => showInExplorer?.Invoke(Selection.SelectedItems[0].Path),
            () => Selection.Count == 1 && showInExplorer is not null);
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        ClearFiltersCommand = new RelayCommand(ClearFilters, () => ActiveFilterCount > 0);
        ClearAllCommand = new RelayCommand(ClearAll);
        ArchiveCommand = new RelayCommand(() => _ = ArchiveSelectedAsync(), () => CanArchive);
        EnableCommand = new RelayCommand(() => _ = EnableSelectedAsync(), () => CanEnable);
        DisableCommand = new RelayCommand(() => _ = DisableSelectedAsync(), () => CanDisable);
        DeleteCommand = new RelayCommand(() => _ = DeleteSelectedAsync(), () => CanDelete);
        KeepCommand = new RelayCommand(() => _ = KeepSelectedAsync(), () => CanKeep);
        MoveBackCommand = new RelayCommand(() => _ = MoveBackSelectedAsync(), () => CanMoveBack);
        MoveAllKeptBackCommand = new RelayCommand(() => _ = MoveAllKeptBackAsync(), () => MoveBackStager is not null && !_isStaging && HasKept);
        DebloatCommand = new RelayCommand(
            () => _ = StageAsync(DebloatStager!, PackageLocation.AddonPackages),
            () => DebloatStager is not null && !_isStaging && Selection.SelectedItems.Any(r => r.Record.Location == PackageLocation.AddonPackages));
        RestoreOriginalCommand = new RelayCommand(
            () => _ = StageAsync(RestoreOriginalStager!, PackageLocation.AddonPackages),
            () => RestoreOriginalStager is not null && !_isStaging && Selection.SelectedItems.Any(r => r.ArchiveState is ArchiveState.Differs or ArchiveState.Stripped));
        StripCodeCommand = new RelayCommand(() => _ = StripCodeSelectedAsync(), () => CanStripCode);
        DisableCreatorCommand = new RelayCommand(() => _ = BulkCreatorAsync(disable: true), () => CanBulkCreator);
        EnableCreatorCommand = new RelayCommand(() => _ = BulkCreatorAsync(disable: false), () => CanBulkCreator);
        OpenSettingsCommand = new RelayCommand(() => Navigate(SettingsSectionViewModel.SectionKey));
        OpenInboxCommand = new RelayCommand(() => Navigate(InboxSectionViewModel.SectionKey));
        // U2-2: the summary cards, on the Library only. Total clears the card filter; Healthy and Needs
        // review filter the list, and clicking the one that is on turns it off.
        Cards = LooksOnly ? [] :
        [
            new SummaryCardViewModel(TotalCard, "Total packages", "\uE8F1", SummaryCardViewModel.AccentTone, new RelayCommand(() => StatusFilter = null))
            {
                ToolTip = "Packages in the locations the list shows, before search and other filters. Click to show them all.",
            },
            new SummaryCardViewModel(SizeCard, "Library size", "\uEDA2", SummaryCardViewModel.NeutralTone)
            {
                ToolTip = "Disk space the files of those packages take.",
            },
            new SummaryCardViewModel(HealthyCard, "Healthy", "\uE73E", SummaryCardViewModel.HealthyTone, new RelayCommand(() => ToggleStatus(HealthyFilter)))
            {
                ToolTip = "Packages with none of the problems counted under Needs review. Click to show only these.",
            },
            new SummaryCardViewModel(NeedsReviewCard, "Needs review", "\uE7BA", SummaryCardViewModel.ReviewTone, new RelayCommand(() => ToggleStatus(NeedsReviewFilter)))
            {
                ToolTip = "Packages with missing dependencies, an unreadable file, a second installed copy or flagged plugin code, as the health check finds them. Problems you marked Ignore there don't count. Click to show only these.",
            },
        ];
        UpdateCardStates();
        MarkLookCommand = new RelayCommand(() => SetLook(LookOverride.Look), () => CanSetLook);
        MarkNotLookCommand = new RelayCommand(() => SetLook(LookOverride.NotLook), () => CanSetLook);
        ClearLookCommand = new RelayCommand(() => SetLook(LookOverride.None), () => CanSetLook && Selection.SelectedItems.Any(r => r.Look?.Overridden == true));
        ToggleFavoriteCommand = new RelayCommand(ToggleFavorite, () => CanMark);
        SetRatingCommand = new RelayCommand(p => SetRating(Stars(p)), _ => CanMark);
        RateCommand = new RelayCommand(p => Rate(Stars(p)), _ => CanMark);
        AddTagCommand = new RelayCommand(AddTag, () => CanMark && UserStore.Normalize(_tagInput).Length > 0);
        RemoveTagCommand = new RelayCommand(p => RemoveTag(p as string), p => CanMark && p is string);
        AddToCollectionCommand = new RelayCommand(
            p => AddToCollection(p as string ?? _collectionInput),
            p => CanMark && UserStore.Normalize(p as string ?? _collectionInput).Length > 0);
        RemoveFromCollectionCommand = new RelayCommand(p => RemoveFromCollection(p as string), p => CanMark && p is string);
        EditNoteCommand = new RelayCommand(EditNote, () => CanMark);
        ClearNoteCommand = new RelayCommand(ClearNote, () => CanMark && Selection.SelectedItems.Any(r => r.HasNote));
        RefreshCollections();
    }

    /// <summary>D16-2: opens the note editor above the list for the selected packages.</summary>
    public ICommand EditNoteCommand { get; }

    /// <summary>D16-2: clears the note that shows on each selected package.</summary>
    public ICommand ClearNoteCommand { get; }

    /// <summary>"Add note…" or "Edit note…", for the menu.</summary>
    public string EditNoteText => Selection.SelectedItems.Any(r => r.HasNote) ? "Edit note\u2026" : "Add note\u2026";

    /// <summary>The note editor above the list, opened from the context menu; null when closed.</summary>
    public NoteEditorViewModel? NoteEditor
    {
        get => _noteEditor;
        private set
        {
            if (SetProperty(ref _noteEditor, value))
                OnPropertyChanged(nameof(IsNoteEditorOpen));
        }
    }

    public bool IsNoteEditorOpen => _noteEditor is not null;

    /// <summary>Closes the editor above the list; with <paramref name="save"/>, unsaved text is saved first (Esc cancels instead).</summary>
    private void CloseNoteEditor(bool save)
    {
        var editor = _noteEditor;
        // Closed before saving: the save re-filters the list, which reports a selection change again.
        NoteEditor = null;
        if (!save || editor is not { IsDirty: true })
            return;
        // The box started empty because the packages had different notes: saving on the way out
        // would replace them all, so only an explicit Save does that.
        if (editor.IsMixed)
            Notice = "Note not saved: the selected packages had different notes.";
        else
            editor.Save();
    }

    /// <summary>The same files, in any order (rows are rebuilt on a rescan, so compare by path).</summary>
    private static bool SamePackages(IReadOnlyList<PackageRowViewModel> a, IReadOnlyList<PackageRowViewModel> b) =>
        a.Count == b.Count && a.Select(r => r.Path).ToHashSet(Text).SetEquals(b.Select(r => r.Path));

    public void EditNote()
    {
        if (CanMark)
            NoteEditor = NewNoteEditor(Selection.SelectedItems.ToList(), () => NoteEditor = null);
    }

    public void ClearNote()
    {
        if (CanMark)
            SaveNote(Selection.SelectedItems.ToList(), null, false);
    }

    /// <summary>A note editor for these rows, for the detail pane (no close) or above the list.</summary>
    public NoteEditorViewModel? NewNoteEditor(IReadOnlyList<PackageRowViewModel> rows, Action? close = null) =>
        _user is null ? null : new NoteEditorViewModel(rows, SaveNote, close);

    /// <summary>Saves at once (D16-2: notes never go through the queue); false, with a notice, when user.json couldn't be saved.</summary>
    private bool SaveNote(IReadOnlyList<PackageRowViewModel> rows, string? note, bool versionOnly)
    {
        if (_user is null)
            return false;
        // An unreadable file has no Creator.Package to keep a note under.
        var unreadable = rows.Count(r => r.Record.PackageId is null);
        var targets = rows.Where(r => r.Record.PackageId is not null).Select(r => (r.Record.PackageId!, r.Version)).ToList();
        if (unreadable > 0)
        {
            Notice = targets.Count == 0
                ? (rows.Count == 1 ? "This package is unreadable, so it can't have a note." : "These packages are unreadable, so they can't have a note.")
                : $"The note was saved, except on {unreadable:N0} unreadable {(unreadable == 1 ? "package" : "packages")}, which can't have a note.";
        }
        if (targets.Count == 0)
            return false;
        try
        {
            _user.SetNote(targets, note, versionOnly);
            OnPropertyChanged(nameof(EditNoteText));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice($"user.json couldn't be saved: {ex.Message}", isError: true);
            return false;
        }
    }

    /// <summary>Puts the user's note on a row: its version's own note, else the note for every version.</summary>
    private void ApplyNote(PackageRowViewModel row)
    {
        var id = row.Record.PackageId;
        row.SetNote(_user?.Note(id, row.Version), _user?.HasVersionNote(id, row.Version) == true);
    }

    /// <summary>What is typed in the collection box of the detail pane.</summary>
    public string CollectionInput
    {
        get => _collectionInput;
        set => SetProperty(ref _collectionInput, value ?? "");
    }

    /// <summary>
    /// Adds the selected packages to the collection named in the parameter (from the menu), or else
    /// to the one typed in the pane, creating it if needed.
    /// </summary>
    public ICommand AddToCollectionCommand { get; }

    /// <summary>Takes the selected packages out of the collection in the parameter.</summary>
    public ICommand RemoveFromCollectionCommand { get; }

    /// <summary>Every collection, for the collection box's autocomplete.</summary>
    public IReadOnlyList<string> AllCollections
    {
        get => _allCollections;
        private set => SetProperty(ref _allCollections, value);
    }

    /// <summary>The context menu's "Add to collection" items, one per collection.</summary>
    public IReadOnlyList<MenuCommandItem> AddToCollectionItems
    {
        get => _addToCollectionItems;
        private set
        {
            if (SetProperty(ref _addToCollectionItems, value))
                OnPropertyChanged(nameof(HasCollections));
        }
    }

    public bool HasCollections => _addToCollectionItems.Count > 0;

    /// <summary>The collections the selected packages are in, each with how many of them.</summary>
    public IReadOnlyList<SelectionTagViewModel> SelectionCollections
    {
        get => _selectionCollections;
        private set => SetProperty(ref _selectionCollections, value);
    }

    public void AddToCollection(string? name)
    {
        var collection = UserStore.Normalize(name);
        if (!CanMark || collection.Length == 0)
            return;
        Mark(ids => _user!.AddToCollection(ids, collection));
        CollectionInput = "";
    }

    public void RemoveFromCollection(string? name)
    {
        if (CanMark && name is not null)
            Mark(ids => _user!.RemoveFromCollection(ids, name));
    }

    private void RefreshCollections()
    {
        if (_user is null)
            return;
        AllCollections = _user.AllCollections().Select(c => c.Name).ToList();
        AddToCollectionItems = AllCollections.Select(c => new MenuCommandItem(c, AddToCollectionCommand, c)).ToList();
        CollectionFilters = [NameFilterOption.Any, .. AllCollections.Select(c => new NameFilterOption(c, c))];
        if (_collectionFilter is not null && !AllCollections.Contains(_collectionFilter, Text))
        {
            _collectionFilter = null;
            OnPropertyChanged(nameof(CollectionFilter));
            FiltersChanged();
        }
        else
        {
            OnPropertyChanged(nameof(CollectionFilter));
        }
    }

    private void UpdateSelectionCollections()
    {
        var selected = Selection.SelectedItems;
        SelectionCollections = selected
            .SelectMany(r => r.Collections)
            .GroupBy(c => c, Text)
            .Select(g => new SelectionTagViewModel(g.First(), g.Count(), selected.Count, RemoveFromCollectionCommand, IsCollection: true))
            .ToList();
    }

    /// <summary>What is typed in the tag box of the detail pane.</summary>
    public string TagInput
    {
        get => _tagInput;
        set => SetProperty(ref _tagInput, value ?? "");
    }

    /// <summary>Adds the typed tag to every selected package and empties the box.</summary>
    public ICommand AddTagCommand { get; }

    /// <summary>Removes the tag in the parameter from every selected package.</summary>
    public ICommand RemoveTagCommand { get; }

    /// <summary>Every tag in use, for the tag box's autocomplete.</summary>
    public IReadOnlyList<string> AllTags
    {
        get => _allTags;
        private set => SetProperty(ref _allTags, value);
    }

    /// <summary>The tags on the selected packages, each with how many of them carry it.</summary>
    public IReadOnlyList<SelectionTagViewModel> SelectionTags
    {
        get => _selectionTags;
        private set => SetProperty(ref _selectionTags, value);
    }

    public void AddTag()
    {
        var tag = UserStore.Normalize(_tagInput);
        if (!CanMark || tag.Length == 0)
            return;
        Mark(ids => _user!.AddTag(ids, tag));
        TagInput = "";
    }

    public void RemoveTag(string? tag)
    {
        if (CanMark && tag is not null)
            Mark(ids => _user!.RemoveTag(ids, tag));
    }

    private void RefreshTags()
    {
        AllTags = _user!.AllTags().Select(t => t.Tag).ToList();
        TagFilters = [NameFilterOption.Any, .. AllTags.Select(t => new NameFilterOption(t, t))];
        // A filter on a tag that was renamed or deleted would hide everything.
        if (_tagFilter is not null && !AllTags.Contains(_tagFilter, Text))
        {
            _tagFilter = null;
            OnPropertyChanged(nameof(TagFilter));
            FiltersChanged();
        }
        else
        {
            OnPropertyChanged(nameof(TagFilter));
        }
    }

    private void UpdateSelectionTags()
    {
        var selected = Selection.SelectedItems;
        SelectionTags = selected
            .SelectMany(r => r.Tags)
            .GroupBy(t => t, Text)
            .Select(g => new SelectionTagViewModel(g.First(), g.Count(), selected.Count, RemoveTagCommand))
            .ToList();
    }

    /// <summary>Favorite or not, for the selection: if any selected package isn't one, all become favorites.</summary>
    public ICommand ToggleFavoriteCommand { get; }

    /// <summary>Sets the selection's rating to the parameter (0 to 5; 0 clears). For the menu and the 0-5 keys.</summary>
    public ICommand SetRatingCommand { get; }

    /// <summary>A star in the detail pane: sets that rating, or clears it when it is already the rating.</summary>
    public ICommand RateCommand { get; }

    /// <summary>Favorites and ratings are kept, so the commands and filters for them apply.</summary>
    public bool HasMarks => _user is not null;

    private bool CanMark => _user is not null && Selection.HasSelection;

    /// <summary>R1-15: hides the selected looks from the Looks list, or unhides them when all are hidden. A mark, not a file change.</summary>
    public ICommand ToggleHiddenCommand => _toggleHiddenCommand ??= new RelayCommand(ToggleHidden, () => CanMark && LooksOnly);

    private ICommand? _toggleHiddenCommand;

    /// <summary>"Hide", "Hide 3", "Unhide" or "Unhide 3", for the menu.</summary>
    public string HideButtonText
    {
        get
        {
            var rows = Selection.SelectedItems;
            var verb = rows.Count > 0 && rows.All(r => r.IsHidden) ? "Unhide" : "Hide";
            return rows.Count <= 1 ? verb : $"{verb} {rows.Count:N0}";
        }
    }

    /// <summary>The Looks list shows hidden looks too, marked "Hidden" (R1-15).</summary>
    public bool ShowHidden
    {
        get => _state.ShowHidden;
        set
        {
            if (_state.ShowHidden == value)
                return;
            _state.ShowHidden = value;
            OnPropertyChanged();
            RecountLocations();
            ApplyFilter();
        }
    }

    /// <summary>Hidden looks are left out right now.</summary>
    private bool HidesLooks => LooksOnly && !_state.ShowHidden && _all.Any(r => r.IsHidden);

    public void ToggleHidden()
    {
        if (!CanMark || !LooksOnly)
            return;
        var hide = Selection.SelectedItems.Any(r => !r.IsHidden);
        Mark(ids => _user!.SetHidden(ids, hide));
        OnPropertyChanged(nameof(HideButtonText));
    }

    public void ToggleFavorite()
    {
        if (!CanMark)
            return;
        var favorite = Selection.SelectedItems.Any(r => !r.IsFavorite);
        Mark(ids => _user!.SetFavorite(ids, favorite));
    }

    public void SetRating(int stars)
    {
        if (CanMark)
            Mark(ids => _user!.SetRating(ids, stars));
    }

    private void Rate(int stars) =>
        SetRating(Selection.SelectedItems.All(r => r.Rating == stars) ? 0 : stars);

    private static int Stars(object? parameter) => parameter switch
    {
        int n => n,
        string text when int.TryParse(text, out var n) => n,
        _ => 0,
    };

    /// <summary>Saves at once (user data never goes through the queue); a failed save is shown as a notice.</summary>
    private void Mark(Action<IReadOnlyList<string>> change)
    {
        var ids = Selection.SelectedItems.Select(r => r.Record.PackageId).OfType<string>().ToList();
        try
        {
            change(ids);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice($"user.json couldn't be saved: {ex.Message}", isError: true);
        }
    }

    /// <summary>Updates the rows of the changed packages in place, and re-applies filters and sort that use them.</summary>
    private void OnUserChanged(IReadOnlyCollection<string> ids)
    {
        var changed = new HashSet<string>(ids, Text);
        foreach (var row in _all)
        {
            if (row.Record.PackageId is { } id && changed.Contains(id))
            {
                row.SetMarks(_user!.IsFavorite(id), _user.Rating(id), _user.Tags(id), _user.CollectionsOf(id));
                row.IsDisabled = !row.IsInstalled && _user.Disabled(row.Record.FullName) is not null;
                row.BundleAccepted = _user.BundleAccepted(id);
                row.IsHidden = _user.IsHidden(id);
                // D16-1: a reclassification shows at once; the files move only on the next sort.
                row.Type = TypeOf(row.Record, row.Look);
                ApplyNote(row);
            }
        }
        if (Detail is PackageDetailViewModel { Row: { } shownRow } && shownRow.Record.PackageId is { } shownId && changed.Contains(shownId))
            UpdateSortText(shownRow);
        // D16-2: an open note editor that has no unsaved text shows the note as it is now.
        if (Detail is PackageDetailViewModel { NoteEditor: { } paneNote })
            paneNote.Refresh();
        _noteEditor?.Refresh();
        RefreshTags();
        RefreshCollections();
        UpdateSelectionTags();
        UpdateSelectionCollections();
        RecountLocations();
        if (Text.Equals(SortColumn, FavoriteColumn) || Text.Equals(SortColumn, RatingColumn) || Text.Equals(SortColumn, NoteColumn)
            || Text.Equals(SortColumn, TypeColumn))
            Apply();
        else if (LooksOnly || _favoritesOnly || _notesOnly || _searchText.Length > 0 || _disabledOnly || _bloatOnly || _ratingFilter is not null || _tagFilter is not null || _collectionFilter is not null)
            ApplyFilter();
    }

    /// <summary>Only look packages: the Looks section.</summary>
    public bool LooksOnly { get; }

    /// <summary>Looks are detected, so rows have a look verdict and the menu has the overrides.</summary>
    public bool HasLooks => _looks is not null;

    /// <summary>Marks the selected packages as looks; applied at once, not through the queue.</summary>
    public ICommand MarkLookCommand { get; }

    public ICommand MarkNotLookCommand { get; }

    /// <summary>Removes the override, so the heuristic decides again.</summary>
    public ICommand ClearLookCommand { get; }

    private bool CanSetLook => _setLook is not null && Selection.HasSelection;

    private void SetLook(LookOverride value)
    {
        if (CanSetLook)
            _setLook!(Selection.SelectedItems.Select(r => r.Record).ToList(), value);
    }

    /// <summary>Stages the selected installed packages for archiving (D4-2); nothing is copied before Apply.</summary>
    public ICommand ArchiveCommand { get; }

    /// <summary>
    /// Stages copies of the selected archive-only packages into AddonPackages (D4-3): back into the
    /// subfolder they were disabled from (D8-1), else to the top.
    /// </summary>
    public ICommand EnableCommand { get; }

    /// <summary>
    /// Stages the selected installed packages for disabling (D8-1): archived first when needed, then
    /// deleted from AddonPackages against the verified archive copy.
    /// </summary>
    public ICommand DisableCommand { get; }

    /// <summary>R1-3: moves the installed packages in the selection to the To be deleted folder, through the queue.</summary>
    public ICommand DeleteCommand { get; }

    /// <summary>Stages Delete for the given packages and says what happened; set by the app.</summary>
    public Func<IReadOnlyList<IndexRecord>, Task<string>>? DeleteStager { get; set; }

    public bool CanDelete => DeleteStager is not null && !_isStaging && Selection.SelectedItems.Any(r => r.Record.Location == PackageLocation.AddonPackages);

    /// <summary>"Delete" or "Delete 3".</summary>
    public string DeleteButtonText
    {
        get
        {
            var n = Selection.SelectedItems.Count(r => r.Record.Location == PackageLocation.AddonPackages);
            return n <= 1 ? "Delete" : $"Delete {n:N0}";
        }
    }

    public Task DeleteSelectedAsync() =>
        CanDelete ? StageAsync(DeleteStager!, PackageLocation.AddonPackages) : Task.CompletedTask;

    /// <summary>R1-14: stages moving the selected installed packages (or copying archived ones) to the Keep folder.</summary>
    public ICommand KeepCommand { get; }

    /// <summary>R1-14: stages moving the selected kept packages back into AddonPackages.</summary>
    public ICommand MoveBackCommand { get; }

    /// <summary>R1-14: stages moving every kept package back into AddonPackages, as one Pending group.</summary>
    public ICommand MoveAllKeptBackCommand { get; }

    /// <summary>Stages Keep for the given packages and says what happened; set by the app.</summary>
    public Func<IReadOnlyList<IndexRecord>, Task<string>>? KeepStager
    {
        get => _keepStager;
        set
        {
            _keepStager = value;
            OnPropertyChanged(nameof(HasKeepFolder));
        }
    }

    private Func<IReadOnlyList<IndexRecord>, Task<string>>? _keepStager;

    /// <summary>Keep is offered: the app sets a stager. Without a Keep folder it says to choose one.</summary>
    public bool HasKeepFolder => _keepStager is not null;

    /// <summary>Stages Move back for the given kept packages, with the Pending group name or null; set by the app.</summary>
    public Func<IReadOnlyList<IndexRecord>, string?, Task<string>>? MoveBackStager { get; set; }

    private IEnumerable<PackageRowViewModel> Keepable =>
        Selection.SelectedItems.Where(r => !r.IsKept && r.Record.Location is PackageLocation.AddonPackages or PackageLocation.Archive);

    private IEnumerable<PackageRowViewModel> MovableBack => Selection.SelectedItems.Where(r => r.Record.Location == PackageLocation.Keep);

    public bool CanKeep => KeepStager is not null && !_isStaging && Keepable.Any();

    public bool CanMoveBack => MoveBackStager is not null && !_isStaging && MovableBack.Any();

    /// <summary>"Keep" or "Keep 3".</summary>
    public string KeepButtonText => Count("Keep", Keepable.Count());

    /// <summary>"Move back to AddonPackages" or "Move 3 back to AddonPackages".</summary>
    public string MoveBackButtonText
    {
        get
        {
            var n = MovableBack.Count();
            return n <= 1 ? "Move back to AddonPackages" : $"Move {n:N0} back to AddonPackages";
        }
    }

    private static string Count(string verb, int n) => n <= 1 ? verb : $"{verb} {n:N0}";

    public Task KeepSelectedAsync() =>
        CanKeep ? StageRecordsAsync(KeepStager!, Keepable.Select(r => r.Record).ToList()) : Task.CompletedTask;

    public Task MoveBackSelectedAsync() =>
        CanMoveBack ? StageRecordsAsync(records => MoveBackStager!(records, null), MovableBack.Select(r => r.Record).ToList()) : Task.CompletedTask;

    /// <summary>Every kept package, not only the ones shown, back into AddonPackages.</summary>
    public Task MoveAllKeptBackAsync()
    {
        if (MoveBackStager is null || !HasKept)
            return Task.CompletedTask;
        var kept = _all.Where(r => r.Record.Location == PackageLocation.Keep).Select(r => r.Record).ToList();
        return StageRecordsAsync(records => MoveBackStager(records, $"Move kept {_noun} back to AddonPackages ({records.Count:N0})"), kept);
    }

    /// <summary>
    /// Stages de-bloating the selected installed packages (D12-4): their bundled copies of installed
    /// originals go, and their references point at the originals. Set by the app.
    /// </summary>
    public Func<IReadOnlyList<IndexRecord>, Task<string>>? DebloatStager { get; set; }

    /// <summary>
    /// Stages stripping the flagged code from the given installed packages (U1-5), as one Pending
    /// group when there are several, and says what happened. Set by the app.
    /// </summary>
    public Func<IReadOnlyList<IndexRecord>, Task<string>>? CodeStripStager { get; set; }

    /// <summary>U1-5: stages removing the flagged plugin files from the selected installed packages; the original is archived first.</summary>
    public ICommand StripCodeCommand { get; }

    private IEnumerable<PackageRowViewModel> CodeStrippable =>
        Selection.SelectedItems.Where(r => r.Record.Location == PackageLocation.AddonPackages && r.IsSecurityFlagged);

    public bool CanStripCode => CodeStripStager is not null && !_isStaging && CodeStrippable.Any();

    /// <summary>"Strip flagged code" or "Strip flagged code from 3".</summary>
    public string StripCodeButtonText
    {
        get
        {
            var n = CodeStrippable.Count();
            return n <= 1 ? "Strip flagged code" : $"Strip flagged code from {n:N0}";
        }
    }

    public Task StripCodeSelectedAsync() =>
        CanStripCode ? StageRecordsAsync(CodeStripStager!, CodeStrippable.Select(r => r.Record).ToList()) : Task.CompletedTask;

    /// <summary>
    /// Stages Sort into folders (D16-1) for the given packages under the given Pending group, and says
    /// what happened. Set by the app.
    /// </summary>
    public Func<IReadOnlyList<IndexRecord>, string, Task<string>>? SortStager
    {
        get => _sortStager;
        set
        {
            _sortStager = value;
            OnPropertyChanged(nameof(CanSortIntoFolders));
        }
    }

    private Func<IReadOnlyList<IndexRecord>, string, Task<string>>? _sortStager;

    /// <summary>Where a sort would put one package, for the detail pane (D16-1). Set by the app.</summary>
    public Func<IndexRecord, SortPreview>? SortPreviewer { get; set; }

    /// <summary>Sort into folders is offered: the app set a stager.</summary>
    public bool CanSortIntoFolders => _sortStager is not null;

    private ICommand? _sortCommand;
    private ICommand? _sortFolderCommand;
    private ICommand? _setTypeCommand;

    /// <summary>D16-1: stages moving the selected installed and archived packages into their type and creator folders.</summary>
    public ICommand SortCommand => _sortCommand ??= new RelayCommand(() => _ = SortSelectedAsync(), () => CanSortSelection);

    /// <summary>D16-1: stages sorting every package in the folder chosen in the folder view.</summary>
    public ICommand SortFolderCommand => _sortFolderCommand ??= new RelayCommand(() => _ = SortFolderAsync(), () => CanSortFolder);

    /// <summary>D16-1: reclassifies the selection; the parameter is a type id, or null to let the rule decide. Moves nothing.</summary>
    public ICommand SetTypeCommand => _setTypeCommand ??= new RelayCommand(p => SetType(p as string), _ => CanMark);

    private IEnumerable<PackageRowViewModel> Sortable =>
        Selection.SelectedItems.Where(r => r.Record.Location is PackageLocation.AddonPackages or PackageLocation.Archive);

    public bool CanSortSelection => SortStager is not null && !_isStaging && Sortable.Any();

    public bool CanSortFolder => SortStager is not null && !_isStaging && IsFolderFiltered;

    /// <summary>"Sort into folders" or "Sort 3 into folders".</summary>
    public string SortButtonText
    {
        get
        {
            var n = Sortable.Count();
            return n <= 1 ? "Sort into folders" : $"Sort {n:N0} into folders";
        }
    }

    /// <summary>"Sort this folder (12)": the packages in the folder chosen in the folder view.</summary>
    public string SortFolderText => IsFolderFiltered ? $"Sort folder {SelectedFolderLabel} into folders" : "Sort folder into folders";

    private string SelectedFolderLabel => string.IsNullOrEmpty(_state.SelectedFolder) ? "AddonPackages" : _state.SelectedFolder!;

    /// <summary>The types to reclassify to, then "Detect automatically".</summary>
    public IReadOnlyList<MenuCommandItem> TypeChoices =>
        _typeChoices ??= PackageTypes.Current.Types.Select(t => new MenuCommandItem(t.Label, SetTypeCommand, t.Id))
            .Append(new MenuCommandItem("Detect automatically", SetTypeCommand, null))
            .ToList();

    private IReadOnlyList<MenuCommandItem>? _typeChoices;

    public Task SortSelectedAsync()
    {
        if (!CanSortSelection)
            return Task.CompletedTask;
        var records = Sortable.Select(r => r.Record).ToList();
        return StageRecordsAsync(r => SortStager!(r, $"Sort into folders · {Plural(records.Count, "selected package")}"), records);
    }

    public Task SortFolderAsync()
    {
        if (!CanSortFolder)
            return Task.CompletedTask;
        var records = _all.Where(InSelectedFolder).Select(r => r.Record).ToList();
        var label = $"Sort into folders · folder {SelectedFolderLabel}";
        return StageRecordsAsync(r => SortStager!(r, label), records);
    }

    private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n:N0} {noun}s";

    private void SetType(string? typeId)
    {
        if (CanMark)
            Mark(ids => _user!.SetSortType(ids, typeId));
    }

    /// <summary>The type of a record: the rule's, with the user's look choice and type choice.</summary>
    private PackageTypeInfo TypeOf(IndexRecord record, LookVerdict? look) =>
        PackageTypeInfo.Of(record, look?.IsLook == true, _user?.SortType(record.PackageId));

    /// <summary>Works out where a sort would put the package shown in the detail pane.</summary>
    private void UpdateSortText(PackageRowViewModel row)
    {
        if (SortPreviewer is not { } preview)
            return;
        SortPreview where;
        try
        {
            where = preview(row.Record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            row.SortText = null;
            return;
        }
        row.SortText = where switch
        {
            { Folder: null } => $"Not sorted: {where.Reason}",
            { InPlace: true } => $"Already sorted, in {where.Folder}",
            { Reason: { } conflict } => $"Sort would put it in {where.Folder}, but {conflict}",
            _ => $"Sort puts it in {where.Folder}",
        };
    }

    /// <summary>What an installed look bundles and where the originals are, for its detail pane (D14-7). Set by the app.</summary>
    public Func<IndexRecord, Task<VarManager.Core.Debloat.BundleReport>>? Bundles { get; set; }

    /// <summary>Stages extracting a bundled morph or texture to the VaM folder (R1-6) and says what happened. Set by the app.</summary>
    public Func<IndexRecord, VarManager.Core.Debloat.BundledItem, Task<string>>? Extractor { get; set; }

    /// <summary>Stages extracting every morph and texture in a bundled folder (R1-9), given the folder name. Set by the app.</summary>
    public Func<IndexRecord, string, IReadOnlyList<VarManager.Core.Debloat.BundledItem>, Task<string>>? FolderExtractor { get; set; }

    /// <summary>How many of a look's bundled items have an identical original installed (D14-8); set by the app once its check is done.</summary>
    public Func<IndexRecord, int>? BundledOriginals { get; set; }

    /// <summary>Switches the "Can be de-bloated" badge off or back on for a package (D14-8). Set by the app.</summary>
    public void SetBundleAccepted(IndexRecord record, bool accepted)
    {
        if (_user is null || record.PackageId is not { } id)
            return;
        try
        {
            _user.SetBundleAccepted(id, accepted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice($"user.json couldn't be saved: {ex.Message}", isError: true);
        }
    }

    /// <summary>Opens a web address in the browser, for the Hub search on a bundled item (D14-9). Set by the app.</summary>
    public Action<string>? OpenUrl { get; set; }

    /// <summary>Strips dependencies from one package's meta.json, from its detail pane (D11-2). Set by the app.</summary>
    public StripActions? Stripper { get; set; }

    private IReadOnlyList<RedoOffer> _redoOffers = [];
    private string? _redoNotice;

    /// <summary>"2 versions of packages you stripped have what you stripped again." (dependencies, or flagged code, U1-5) Null when there are none or it was dismissed.</summary>
    public string? RedoNotice
    {
        get => _redoNotice;
        private set
        {
            if (SetProperty(ref _redoNotice, value))
                OnPropertyChanged(nameof(HasRedoNotice));
        }
    }

    public bool HasRedoNotice => _redoNotice is not null;

    /// <summary>Stages every redo offer (D11-3).</summary>
    public ICommand RedoStripsCommand => _redoStripsCommand ??= new RelayCommand(() => _ = RedoStripsAsync(), () => _redoOffers.Count > 0 && Stripper?.StageRedo is not null && !_isStaging);

    public ICommand DismissRedoCommand => _dismissRedoCommand ??= new RelayCommand(() => RedoNotice = null);

    private ICommand? _redoStripsCommand;
    private ICommand? _dismissRedoCommand;

    private void UpdateRedoOffers(PackageIndex index)
    {
        _redoOffers = Stripper is null || LooksOnly ? [] : Stripper.RedoOffers(index);
        RedoNotice = _redoOffers.Count switch
        {
            0 => null,
            1 => $"A version of a package you stripped has what you stripped again: {_redoOffers[0].Package.FullName} ({_redoOffers[0].What}).",
            var n => $"{n:N0} versions of packages you stripped have what you stripped again.",
        };
        RelayCommand.RaiseCanExecuteChanged();
    }

    private async Task RedoStripsAsync()
    {
        if (Stripper?.StageRedo is not { } stage || _redoOffers.Count == 0)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Notice = await stage(_redoOffers);
            RedoNotice = null;
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Stages putting the archive original back over selected packages that were changed. Set by the app.</summary>
    public Func<IReadOnlyList<IndexRecord>, Task<string>>? RestoreOriginalStager { get; set; }

    /// <summary>The presets the plugin made for a package (P4-4), as full paths; read when the rows are built. Set by the app.</summary>
    public Func<IndexRecord, IReadOnlyList<string>>? GeneratedPresets { get; set; }

    /// <summary>Your own scenes and presets (D9-1), whose references count as uses (D18-6); null counts none. Set by the app.</summary>
    public Func<OwnContentIndex?>? OwnContent { get; set; }

    /// <summary>For the Looks section: selects packages it doesn't list in the Library instead (D18-6).</summary>
    public Action<IReadOnlyList<IndexRecord>>? SelectInLibrary { get; set; }

    /// <summary>Who uses each package (D18-6), built once per <see cref="Load"/> and on <see cref="RecountUsedBy"/>.</summary>
    public DependentsIndex Dependents => _dependents;

    /// <summary>
    /// Used-by counts and lists include archived and kept packages (D18-6); the switch in the
    /// detail pane, remembered. Changing it recounts every row and redraws the pane.
    /// </summary>
    public bool UsedByIncludesStored
    {
        get => _state.UsedByIncludesStored;
        set
        {
            if (value == _state.UsedByIncludesStored)
                return;
            _state.UsedByIncludesStored = value;
            OnPropertyChanged();
            UpdateUsedByCounts();
            UpdateDetail(force: true);
        }
    }

    /// <summary>
    /// Builds the used-by counts again from the current index and own content, for when your own
    /// content was read again after the packages (the same Refresh).
    /// </summary>
    public void RecountUsedBy()
    {
        BuildDependents();
        UpdateUsedByCounts();
        UpdateDetail(force: true);
    }

    private void BuildDependents() =>
        _dependents = new DependentsIndex(_index, _graph, OwnContent?.Invoke(), _looks is { } looks ? r => looks(r).IsLook : null);

    /// <summary>Puts each row's count in place; re-sorts when the list is sorted by it.</summary>
    private void UpdateUsedByCounts()
    {
        var stored = UsedByIncludesStored;
        foreach (var row in _all)
            row.UsedByCount = _dependents.Count(row.Record, stored);
        if (Text.Equals(SortColumn, UsedByColumn))
            Apply();
    }

    /// <summary>
    /// Selects these packages (the used-by list's "Select all", D18-6) so the usual actions apply
    /// to them; nothing is staged. Search, filters and the chosen folder are cleared first when
    /// they hide any, and every version is listed when one isn't its package's newest.
    /// </summary>
    public void SelectPackages(IReadOnlyList<IndexRecord> records)
    {
        var byPath = new Dictionary<string, PackageRowViewModel>(Text);
        foreach (var row in _all)
            byPath.TryAdd(row.Path, row);
        var wanted = new List<PackageRowViewModel>();
        var unlisted = new List<IndexRecord>();
        foreach (var record in records)
        {
            if (byPath.TryGetValue(record.Path, out var row)
                || (row = _all.FirstOrDefault(r => record.FullName is not null && Text.Equals(r.Record.FullName, record.FullName))) is not null)
                wanted.Add(row);
            else
                unlisted.Add(record);
        }
        if (unlisted.Count > 0 && SelectInLibrary is { } library)
        {
            Navigate(SectionKey);
            library(records);
            return;
        }
        if (wanted.Count == 0)
            return;
        if (!wanted.All(Rows.ToHashSet().Contains))
        {
            ClearAll();
            if (wanted.Any(r => r.IsKept && !r.IsInstalled))
                ShowKept = true;
            if (!wanted.All(Rows.ToHashSet().Contains))
                AllVersions = true;
        }
        var shown = Rows.ToHashSet();
        var selected = wanted.Where(shown.Contains).Distinct().ToList();
        if (selected.Count == 0)
            return;
        Selection.SelectOnly(selected);
        RevealRequested?.Invoke(this, selected[0]);
    }

    public ICommand DebloatCommand { get; }

    public ICommand RestoreOriginalCommand { get; }

    /// <summary>The creator of every selected package, when they share one; else null.</summary>
    public string? SelectedCreator
    {
        get
        {
            var creators = Selection.SelectedItems.Select(r => r.Record.Creator).Distinct(Text).ToList();
            return creators is [{ } creator] ? creator : null;
        }
    }

    public bool HasSelectedCreator => _bulk is not null && SelectedCreator is not null;

    /// <summary>"Archive all by Kestrel", for the menu.</summary>
    public string DisableCreatorText => $"Archive all by {SelectedCreator}";

    public string EnableCreatorText => $"Restore all by {SelectedCreator}";

    /// <summary>Stages Disable for every installed package by the selected creator (D8-2).</summary>
    public ICommand DisableCreatorCommand { get; }

    /// <summary>Stages Enable for every package by the selected creator that is only in the archive.</summary>
    public ICommand EnableCreatorCommand { get; }

    private bool CanBulkCreator => _bulk is not null && !_isStaging && SelectedCreator is not null;

    private async Task BulkCreatorAsync(bool disable)
    {
        if (!CanBulkCreator)
            return;
        var group = BulkGroup.Creator(SelectedCreator!);
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Notice = await _bulk!(group, disable);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public bool CanDisable => _disable is not null && !_isStaging && Selection.SelectedItems.Any(r => r.Record.Location == PackageLocation.AddonPackages);

    /// <summary>"Archive" or "Archive 3": takes installed packages out of AddonPackages (R1-2).</summary>
    public string DisableButtonText
    {
        get
        {
            var n = Selection.SelectedItems.Count(r => r.Record.Location == PackageLocation.AddonPackages);
            return n <= 1 ? "Archive" : $"Archive {n:N0}";
        }
    }

    public Task DisableSelectedAsync() =>
        CanDisable ? StageAsync(_disable!, PackageLocation.AddonPackages) : Task.CompletedTask;

    /// <summary>True when the selection has a package that is only in the archive.</summary>
    public bool CanEnable => _enable is not null && !_isStaging && Selection.SelectedItems.Any(r => r.Record.Location == PackageLocation.Archive);

    /// <summary>"Restore" or "Restore 3", for the buttons.</summary>
    public string EnableButtonText
    {
        get
        {
            var n = Selection.SelectedItems.Count(r => r.Record.Location == PackageLocation.Archive);
            return n <= 1 ? "Restore" : $"Restore {n:N0}";
        }
    }

    /// <summary>True when an archive folder is set and the selection has an installed package to archive.</summary>
    public bool CanArchive => _archive is not null && !_isStaging && Selection.SelectedItems.Any(r => r.Record.Location == PackageLocation.AddonPackages);

    /// <summary>"Archive" or "Archive 12", for the buttons.</summary>
    public string ArchiveButtonText
    {
        get
        {
            var n = Selection.SelectedItems.Count(r => r.Record.Location == PackageLocation.AddonPackages);
            return n <= 1 ? "Archive" : $"Archive {n:N0}";
        }
    }

    /// <summary>Plans and stages archive copies of the selected installed packages, then says what happened.</summary>
    public Task ArchiveSelectedAsync() =>
        CanArchive ? StageAsync(_archive!, PackageLocation.AddonPackages) : Task.CompletedTask;

    /// <summary>Plans and stages copies of the selected archive-only packages into AddonPackages.</summary>
    public Task EnableSelectedAsync() =>
        CanEnable ? StageAsync(_enable!, PackageLocation.Archive) : Task.CompletedTask;

    private Task StageAsync(Func<IReadOnlyList<IndexRecord>, Task<string>> stage, PackageLocation from) =>
        StageRecordsAsync(stage, Selection.SelectedItems.Select(r => r.Record).Where(r => r.Location == from).ToList());

    private async Task StageRecordsAsync(Func<IReadOnlyList<IndexRecord>, Task<string>> stage, IReadOnlyList<IndexRecord> records)
    {
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Notice = await stage(records);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Clears search, filters and the chosen folder: everything that can hide a package.</summary>
    public ICommand ClearAllCommand { get; }

    public ICommand OpenSettingsCommand { get; }

    /// <summary>U2-2: the page header's Open Inbox button.</summary>
    public ICommand OpenInboxCommand { get; }

    /// <summary>
    /// U2-2: Total packages, Library size, Healthy and Needs review, under the page header; empty on Looks.
    /// They count what the location filter lists (Installed, Archived, All or your own choice), before
    /// search and the other filters, one per package unless every version is shown.
    /// </summary>
    public IReadOnlyList<SummaryCardViewModel> Cards { get; }

    public bool HasCards => Cards.Count > 0;

    /// <summary>The cards' filter: <see cref="HealthyFilter"/>, <see cref="NeedsReviewFilter"/> or null for none.</summary>
    public string? StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (value is not (HealthyFilter or NeedsReviewFilter))
                value = null;
            if (!SetProperty(ref _statusFilter, value))
                return;
            OnPropertyChanged(nameof(StatusFilterChoice));
            UpdateCardStates();
            FiltersChanged();
        }
    }

    /// <summary>U2-5: the choices of the status dropdown next to search; the first, "All statuses", shows everything.</summary>
    public static IReadOnlyList<StatusFilterOption> StatusFilters { get; } =
    [
        new StatusFilterOption("All statuses", null),
        new StatusFilterOption("Healthy", HealthyFilter),
        new StatusFilterOption("Needs review", NeedsReviewFilter),
    ];

    /// <summary>
    /// U2-5: the status dropdown next to search. It is the cards' filter (<see cref="StatusFilter"/>) by another way in:
    /// choosing here marks the card, clicking a card changes the choice here, and both share the chip and Clear filters.
    /// </summary>
    public StatusFilterOption StatusFilterChoice
    {
        get => StatusFilters.FirstOrDefault(o => o.Value == _statusFilter) ?? StatusFilters[0];
        set => StatusFilter = value?.Value;
    }

    private void ToggleStatus(string filter) => StatusFilter = _statusFilter == filter ? null : filter;

    /// <summary>The cards' width, set by the view; below <see cref="NarrowCardsWidth"/> they go two to a row.</summary>
    public double CardsWidth
    {
        get => _cardsWidth;
        set
        {
            if (SetProperty(ref _cardsWidth, value))
                CardColumns = value > 0 && value < NarrowCardsWidth ? 2 : 4;
        }
    }

    public int CardColumns
    {
        get => _cardColumns;
        private set => SetProperty(ref _cardColumns, value);
    }

    private void UpdateCardStates()
    {
        foreach (var card in Cards)
        {
            card.IsActive = card.Key switch
            {
                TotalCard => _statusFilter is null,
                HealthyCard => _statusFilter == HealthyFilter,
                NeedsReviewCard => _statusFilter == NeedsReviewFilter,
                _ => false,
            };
        }
    }

    /// <summary>
    /// Marks the rows the health check's per-package problems name (<see cref="HealthProblemTypes.PerPackage"/>),
    /// ignored problems left out. Runs the check's own gathering over the index this list was built from,
    /// with the graph it already has; the morph and bloat checks aren't run. Library only.
    /// </summary>
    private void UpdateHealth()
    {
        if (Cards.Count == 0)
            return;
        var paths = HealthCheck.PackagesNeedingReview(new HealthInputs
        {
            Index = _index,
            Graph = _graph,
            Ignored = _user?.HealthIgnored() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        });
        foreach (var row in _all)
            row.ReviewReasons = paths.TryGetValue(row.Path, out var types) ? types : [];
    }

    /// <summary>The numbers on the cards, over the rows the location filter lists.</summary>
    private void RecountCards()
    {
        if (Cards.Count == 0)
            return;
        var scoped = _all.Where(InScope).ToList();
        var review = scoped.Where(r => r.NeedsReview).ToList();
        _reviewKeys = review.Select(PackageKey).ToHashSet(Text);
        var total = AllVersions ? scoped.Count : scoped.Select(PackageKey).Distinct(Text).Count();
        var needs = AllVersions ? review.Count : _reviewKeys.Count;
        Cards[0].Value = total.ToString("N0");
        Cards[1].Value = Formatting.Bytes(scoped.Sum(r => r.Size));
        Cards[2].Value = (total - needs).ToString("N0");
        Cards[3].Value = needs.ToString("N0");
    }

    /// <summary>U2-4: the health check's ignore list, for the detail pane's health line.</summary>
    public IReadOnlySet<string> HealthIgnored => _user?.HealthIgnored() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private void OnHealthIgnoredChanged()
    {
        if (Cards.Count == 0)
            return;
        UpdateHealth();
        RecountCards();
        ApplyFilter();
    }

    /// <summary>Nothing scanned yet; the Library points to Settings.</summary>
    public bool IsEmpty => TotalCount == 0;

    public string EmptyTitle => $"No {_noun} yet";

    public string EmptyText => LooksOnly
        ? "Packages with an appearance preset, or with scenes of people and little else, show up here. To add one, right-click it in the Library and choose Mark as a look."
        : "Choose your VaM folder in Settings, then press Refresh in the status bar.";

    public string NoMatchesTitle => $"No {_noun} match";

    /// <summary>There are packages, but search, filters or the chosen folder hide them all.</summary>
    public bool NoMatches => TotalCount > 0 && Rows.Count == 0;

    /// <summary>
    /// Filters as you type: every word must appear in the creator or package name, so
    /// "acid look" and "acid.look" both find AcidBubbles.Look.
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? ""))
                ApplyFilter();
        }
    }

    public ICommand ClearSearchCommand { get; }

    /// <summary>Location filter: show packages in AddonPackages. Remembered with the other two.</summary>
    public bool ShowAddonPackages
    {
        get => IsShown(PackageLocation.AddonPackages);
        set => SetShown(PackageLocation.AddonPackages, value);
    }

    public bool ShowArchive
    {
        get => IsShown(PackageLocation.Archive);
        set => SetShown(PackageLocation.Archive, value);
    }

    public bool ShowInbox
    {
        get => IsShown(PackageLocation.Inbox);
        set => SetShown(PackageLocation.Inbox, value);
    }

    /// <summary>Quick location preset (R1-7): only AddonPackages. Setting it to true ticks just that location.</summary>
    public bool ShowInstalledOnly
    {
        get => IsOnly(PackageLocation.AddonPackages);
        set => SetPreset(value, PackageLocation.AddonPackages);
    }

    /// <summary>Quick location preset (R1-7): only the archive.</summary>
    public bool ShowArchivedOnly
    {
        get => IsOnly(PackageLocation.Archive);
        set => SetPreset(value, PackageLocation.Archive);
    }

    /// <summary>Quick location preset (R1-7): every location but the Keep folder.</summary>
    public bool ShowAllLocations
    {
        get => !IsLocationFiltered && !_state.ShowKept;
        set => SetPreset(value, null);
    }

    /// <summary>
    /// R1-13: list the looks in the Keep folder. Off by default; while off, a package that is kept
    /// and not installed isn't listed, whatever else holds it.
    /// </summary>
    public bool ShowKept
    {
        get => _state.ShowKept;
        set
        {
            if (_state.ShowKept == value)
                return;
            _state.ShowKept = value;
            RaiseLocations();
            FiltersChanged();
        }
    }

    /// <summary>Quick location preset (R1-13): only the Keep folder.</summary>
    public bool ShowKeptOnly
    {
        get => _state.ShowKept && ListedLocations.All(l => !IsShown(l));
        set
        {
            if (value)
            {
                _state.ShowKept = true;
                _state.HiddenLocations = ListedLocations.Select(PackageRowViewModel.LocationName).ToList();
                FiltersChanged();
            }
            RaiseLocations();
        }
    }

    /// <summary>Whether anything is in the Keep folder: the Kept choices show only then.</summary>
    public bool HasKept
    {
        get => _hasKept;
        private set
        {
            if (SetProperty(ref _hasKept, value))
                RefreshSubEntries();
        }
    }

    private bool _hasKept;

    /// <summary>
    /// U1-2: the quick location filters as sub-entries under Looks in the sidebar, in the backlog's
    /// order. Each sets the same preset as the toolbar button; Kept shows only while something is kept,
    /// like its button.
    /// </summary>
    private SidebarSubEntryViewModel[] LocationEntries() =>
    [
        new(this, "Installed", "Looks in AddonPackages", () => ShowInstalledOnly, () => ShowInstalledOnly = true),
        new(this, "Kept", "Looks in the Keep folder", () => ShowKeptOnly, () => ShowKeptOnly = true, () => HasKept),
        new(this, "Archived", "Looks in the archive", () => ShowArchivedOnly, () => ShowArchivedOnly = true),
        new(this, "All", "Looks in AddonPackages, the archive and the inbox", () => ShowAllLocations, () => ShowAllLocations = true),
    ];

    /// <summary>
    /// Counts for the sidebar sub-entries: the packages each location filter lists with no search or
    /// other filter, hidden looks left out while the list leaves them out. Not run per keystroke:
    /// only when the rows, the hidden marks or "Show hidden looks" change.
    /// </summary>
    private void RecountLocations()
    {
        if (SubEntries.Count != 4)
            return;
        var hides = HidesLooks;
        var listed = hides ? _all.Where(r => !r.IsHidden).ToList() : _all;
        int Count(Func<PackageRowViewModel, bool> shows) => listed.Where(shows).Select(PackageKey).Distinct(Text).Count();
        static bool KeptOnly(PackageRowViewModel r) => r.IsKept && !r.IsInstalled;
        SubEntries[0].Count = Count(r => !KeptOnly(r) && r.Locations.Contains(PackageLocation.AddonPackages));
        SubEntries[1].Count = Count(KeptOnly);
        SubEntries[2].Count = Count(r => !KeptOnly(r) && r.Locations.Contains(PackageLocation.Archive));
        SubEntries[3].Count = Count(r => !KeptOnly(r));
    }

    private void RefreshSubEntries()
    {
        foreach (var entry in SubEntries)
            entry.Refresh();
    }

    /// <summary>The locations the Location filter ticks; the Keep folder has its own switch (<see cref="ShowKept"/>).</summary>
    private static readonly PackageLocation[] ListedLocations = [PackageLocation.AddonPackages, PackageLocation.Archive, PackageLocation.Inbox];

    /// <summary>True while any location is unticked.</summary>
    public bool IsLocationFiltered => _state.HiddenLocations is { Count: > 0 };

    /// <summary>Only packages with missing dependencies.</summary>
    public bool MissingOnly
    {
        get => _missingOnly;
        set
        {
            if (SetProperty(ref _missingOnly, value))
                FiltersChanged();
        }
    }

    /// <summary>Only packages that couldn't be read.</summary>
    public bool UnreadableOnly
    {
        get => _unreadableOnly;
        set
        {
            if (SetProperty(ref _unreadableOnly, value))
                FiltersChanged();
        }
    }

    /// <summary>The choices for the archive filter; the first, "Any", shows everything.</summary>
    public static IReadOnlyList<ArchiveFilterOption> ArchiveFilters { get; } =
    [
        new ArchiveFilterOption("Any", null),
        .. new[] { ArchiveState.NotArchived, ArchiveState.Differs, ArchiveState.Unverified, ArchiveState.Archived, ArchiveState.Stripped, ArchiveState.ArchiveOnly }
            .Select(s => new ArchiveFilterOption(s == ArchiveState.Stripped ? "Stripped or changed" : PackageRowViewModel.ArchiveName(s), s)),
    ];

    /// <summary>Only packages with this archive status; "Any" (or null) for all.</summary>
    public ArchiveFilterOption ArchiveFilter
    {
        get => _archiveFilter ?? ArchiveFilters[0];
        set
        {
            var option = value?.State is null ? null : value;
            if (SetProperty(ref _archiveFilter, option))
                FiltersChanged();
        }
    }

    /// <summary>The choices for the security filter (U1-4); the first, "Any", shows everything.</summary>
    public static IReadOnlyList<SecurityFilterOption> SecurityFilters { get; } =
    [
        new SecurityFilterOption("Any", null),
        new SecurityFilterOption("Security warning", null, Flagged: true),
        .. new[] { SecurityVerdict.PossibleMalware, SecurityVerdict.Suspicious, SecurityVerdict.Clean, SecurityVerdict.NoPlugins }
            .Select(v => new SecurityFilterOption(SecurityReport.Label(v), v)),
    ];

    /// <summary>Only packages with this security scan result (U1-4); "Any" (or null) for all.</summary>
    public SecurityFilterOption SecurityFilter
    {
        get => _securityFilter ?? SecurityFilters[0];
        set
        {
            var option = value is null || (value.Verdict is null && !value.Flagged) ? null : value;
            if (SetProperty(ref _securityFilter, option))
                FiltersChanged();
        }
    }

    /// <summary>Only packages disabled here (archived, taken out of AddonPackages).</summary>
    public bool DisabledOnly
    {
        get => _disabledOnly;
        set
        {
            if (SetProperty(ref _disabledOnly, value))
                FiltersChanged();
        }
    }

    /// <summary>Only looks that bundle items whose original is installed, badge not switched off (D14-8).</summary>
    public bool BloatOnly
    {
        get => _bloatOnly;
        set
        {
            if (SetProperty(ref _bloatOnly, value))
                FiltersChanged();
        }
    }

    /// <summary>Only favorites.</summary>
    public bool FavoritesOnly
    {
        get => _favoritesOnly;
        set
        {
            if (SetProperty(ref _favoritesOnly, value))
                FiltersChanged();
        }
    }

    /// <summary>Only packages with a note (D16-2).</summary>
    public bool NotesOnly
    {
        get => _notesOnly;
        set
        {
            if (SetProperty(ref _notesOnly, value))
                FiltersChanged();
        }
    }

    /// <summary>The choices for the rating filter; the first, "Any", shows everything.</summary>
    public static IReadOnlyList<RatingFilterOption> RatingFilters { get; } =
    [
        new RatingFilterOption("Any", 0),
        .. Enumerable.Range(1, 4).Select(n => new RatingFilterOption($"{new string('★', n)} or more", n)),
        new RatingFilterOption("★★★★★", 5),
    ];

    /// <summary>Only packages rated at least this; "Any" (or null) for all.</summary>
    public RatingFilterOption RatingFilter
    {
        get => _ratingFilter ?? RatingFilters[0];
        set
        {
            var option = value is null || value.Min == 0 ? null : value;
            if (SetProperty(ref _ratingFilter, option))
                FiltersChanged();
        }
    }

    /// <summary>"Any", then every tag in use.</summary>
    public IReadOnlyList<NameFilterOption> TagFilters
    {
        get => _tagFilters;
        private set => SetProperty(ref _tagFilters, value);
    }

    /// <summary>Only packages with this tag; "Any" for all.</summary>
    public NameFilterOption TagFilter
    {
        get => _tagFilter is null ? NameFilterOption.Any : _tagFilters.FirstOrDefault(o => Text.Equals(o.Value, _tagFilter)) ?? NameFilterOption.Any;
        set
        {
            var tag = value?.Value;
            if (Text.Equals(tag, _tagFilter))
                return;
            _tagFilter = tag;
            OnPropertyChanged();
            FiltersChanged();
        }
    }

    /// <summary>"Any", then every collection.</summary>
    public IReadOnlyList<NameFilterOption> CollectionFilters
    {
        get => _collectionFilters;
        private set => SetProperty(ref _collectionFilters, value);
    }

    /// <summary>Only packages in this collection; "Any" for all.</summary>
    public NameFilterOption CollectionFilter
    {
        get => _collectionFilter is null ? NameFilterOption.Any : _collectionFilters.FirstOrDefault(o => Text.Equals(o.Value, _collectionFilter)) ?? NameFilterOption.Any;
        set
        {
            var name = value?.Value;
            if (Text.Equals(name, _collectionFilter))
                return;
            _collectionFilter = name;
            OnPropertyChanged();
            FiltersChanged();
        }
    }

    /// <summary>Shows only the packages with this tag, for a tag clicked elsewhere.</summary>
    public void FilterByTag(string tag) => TagFilter = new NameFilterOption(tag, tag);

    /// <summary>The active filters as removable chips (the search box is not a chip).</summary>
    public ObservableCollection<FilterChip> Chips { get; } = [];

    public int ActiveFilterCount =>
        (_missingOnly ? 1 : 0) + (_unreadableOnly ? 1 : 0) + (IsLocationFiltered ? 1 : 0) + (_archiveFilter is not null ? 1 : 0)
        + (_favoritesOnly ? 1 : 0) + (_notesOnly ? 1 : 0) + (_ratingFilter is not null ? 1 : 0) + (_tagFilter is not null ? 1 : 0)
        + (_collectionFilter is not null ? 1 : 0) + (_disabledOnly ? 1 : 0) + (_bloatOnly ? 1 : 0)
        + (_securityFilter is not null ? 1 : 0) + (_statusFilter is not null ? 1 : 0);

    /// <summary>"Filters" or "Filters · 2".</summary>
    public string FiltersButtonText => ActiveFilterCount == 0 ? "Filters" : $"Filters · {ActiveFilterCount}";

    public ICommand ClearFiltersCommand { get; }

    /// <summary>Folder view (the tree beside the grid or list) instead of the flat view; remembered.</summary>
    public bool IsFolderView
    {
        get => _state.FolderView;
        set
        {
            if (value == _state.FolderView)
                return;
            _state.FolderView = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SortFolderText));
            ApplyFilter();
        }
    }

    /// <summary>"All packages", then AddonPackages with its subfolders nested below.</summary>
    public IReadOnlyList<FolderNodeViewModel> FolderTree
    {
        get => _folderTree;
        private set => SetProperty(ref _folderTree, value);
    }

    /// <summary>The folder chosen in the tree, relative to AddonPackages ("" for AddonPackages); null for all packages.</summary>
    public string? SelectedFolder => _state.SelectedFolder;

    /// <summary>A chosen folder also shows what is in its subfolders; on by default, remembered.</summary>
    public bool IncludeSubfolders
    {
        get => _state.IncludeSubfolders ?? true;
        set
        {
            if (value == IncludeSubfolders)
                return;
            _state.IncludeSubfolders = value;
            OnPropertyChanged();
            ApplyFilter();
        }
    }

    /// <summary>Chooses a folder by its path relative to AddonPackages; null shows all packages.</summary>
    public void SelectFolder(string? path)
    {
        var node = path is null ? FolderTree.FirstOrDefault() : _folderNodes.GetValueOrDefault(path);
        if (node is not null)
            node.IsSelected = true;
    }

    public event EventHandler? SelectionChanged;

    public SelectionModel<PackageRowViewModel> Selection { get; } = new();

    /// <summary>The visible rows, sorted. Replaced as a whole on reload, sort and filter.</summary>
    public IReadOnlyList<PackageRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// <summary>Packages, or files when every version is shown.</summary>
    public int TotalCount => AllVersions ? _all.Count : _packageCount;

    private int _packageCount;

    /// <summary>
    /// Every version as its own row, instead of one row per package (D14-1): the newest installed
    /// version, else the newest. Off by default; remembered for the section.
    /// </summary>
    public bool AllVersions
    {
        get => _state.AllVersions;
        set
        {
            if (value == _state.AllVersions)
                return;
            _state.AllVersions = value;
            OnPropertyChanged();
            RecountCards();
            ApplyFilter();
        }
    }

    /// <summary>Shows every version and selects this file, for acting on one that isn't the newest.</summary>
    public void ShowVersion(PackageRowViewModel row)
    {
        AllVersions = true;
        Open(row.Record);
    }

    /// <summary>Creator.Package, the key favorites and tags use; the path for a file without a name.</summary>
    private static string PackageKey(PackageRowViewModel row) => row.Record.PackageId ?? row.Path;

    /// <summary>
    /// One row per package from the rows that match: the newest installed, else the newest, in their
    /// sorted place. Only packages with several files need choosing, so the rest cost one check each.
    /// </summary>
    private static List<PackageRowViewModel> OnePerPackage(IReadOnlyList<PackageRowViewModel> rows)
    {
        var best = new Dictionary<string, PackageRowViewModel>(Text);
        foreach (var row in rows)
        {
            if (row.OtherVersions.Count == 0)
                continue;
            var key = PackageKey(row);
            if (!best.TryGetValue(key, out var shown) || Better(row, shown))
                best[key] = row;
        }
        return best.Count == 0 ? rows.ToList() : rows.Where(r => r.OtherVersions.Count == 0 || best[PackageKey(r)] == r).ToList();
    }

    private static bool Better(PackageRowViewModel a, PackageRowViewModel b) =>
        a.IsInstalled != b.IsInstalled ? a.IsInstalled : (a.Version ?? -1) > (b.Version ?? -1);

    /// <summary>Grid (the default) or list; remembered for the section.</summary>
    public bool IsGridMode
    {
        get => !Text.Equals(_state.ViewMode, ListMode);
        set
        {
            if (value == IsGridMode)
                return;
            _state.ViewMode = value ? GridMode : ListMode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsListMode));
        }
    }

    public bool IsListMode
    {
        get => !IsGridMode;
        set => IsGridMode = !value;
    }

    /// <summary>Tile width from the slider; remembered.</summary>
    public double TileSize
    {
        get => _state.TileSize!.Value;
        set
        {
            value = Math.Clamp(Math.Round(value), MinTileSize, MaxTileSize);
            if (value == _state.TileSize)
                return;
            _state.TileSize = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TileImageHeight));
            UpdateGridColumns();
        }
    }

    /// <summary>Thumbnails are portrait, like VaM's preset images.</summary>
    public double TileImageHeight => Math.Round(TileSize * 1.25);

    /// <summary>The grid's usable width, set by the view; it decides how many tiles fit in a row.</summary>
    public double GridWidth
    {
        get => _gridWidth;
        set
        {
            if (SetProperty(ref _gridWidth, value))
                UpdateGridColumns();
        }
    }

    public int GridColumns => _gridColumns;

    /// <summary>The visible rows in tile rows of <see cref="GridColumns"/>, for the virtualized grid.</summary>
    public IReadOnlyList<TileRow> TileRows
    {
        get => _tileRows;
        private set => SetProperty(ref _tileRows, value);
    }

    /// <summary>Tiles show their checkbox on hover and when selected; once two or more are selected, on every tile.</summary>
    public bool ShowAllCheckboxes => Selection.Count >= 2;

    /// <summary>"6,214 packages", or "412 of 6,214 packages" while filtered.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    public string SortColumn => _state.SortColumn!;

    public bool SortDescending => _state.SortDescending;

    /// <summary>The list's remembered column widths, read and written by the view.</summary>
    public IDictionary<string, double> ColumnWidths => _state.ColumnWidths;

    public ICommand CopyNamesCommand { get; }

    public ICommand ShowInExplorerCommand { get; }

    /// <summary>Shows any file in Explorer, such as a generated preset (D14-3); null without Explorer.</summary>
    public ICommand? ShowFileCommand(string path) =>
        _showInExplorer is { } show ? new RelayCommand(() => show(path)) : null;

    public int SelectedCount => Selection.Count;

    public long SelectedSize => Selection.SelectedItems.Sum(r => r.Size);

    /// <summary>Rebuilds the rows from the index; the selection is kept by file path.</summary>
    public void Load(PackageIndex index)
    {
        var selectedPaths = new HashSet<string>(Selection.SelectedItems.Select(r => r.Path), Text);
        var graph = _graph = new DependencyGraph(index);
        _index = index;
        BuildDependents();
        var root = _addonPackagesRoot();
        var collections = _user?.CollectionsByPackage();
        _all = [];
        foreach (var group in index.Records.GroupBy(r => r.FullName ?? r.Path, Text))
        {
            var locations = group.Select(r => r.Location).Distinct().Order().ToList();
            var installed = group.Where(r => r.Location == PackageLocation.AddonPackages).ToList();
            var shown = installed.Count > 0
                ? installed
                // Not installed: show the kept file, else the main archive copy, else a re-upload, else the inbox file.
                : [group.OrderBy(r => r.Location == PackageLocation.Keep ? 0 : r.Location != PackageLocation.Archive ? 3 : r.IsReupload ? 2 : 1).First()];
            foreach (var record in shown)
            {
                var look = _looks?.Invoke(record);
                if (LooksOnly && look?.IsLook != true)
                    continue;
                var folder = record.Location == PackageLocation.AddonPackages ? FolderOf(record.Path, root) : "";
                var archive = _user is null ? ArchiveStatusResolver.For(record, index) : StripLog.Status(record, index, _user);
                var row = new PackageRowViewModel(record, folder, graph.MissingDependencies(record).Count, _thumbnails, locations, archive, look)
                {
                    GeneratedPresets = look?.IsLook == true ? GeneratedPresets?.Invoke(record) ?? [] : [],
                    BundledOriginals = look?.IsLook == true ? BundledOriginals?.Invoke(record) ?? 0 : 0,
                    BundleAccepted = _user?.BundleAccepted(record.PackageId) ?? false,
                };
                if (_user is not null)
                    row.SetMarks(_user.IsFavorite(record.PackageId), _user.Rating(record.PackageId), _user.Tags(record.PackageId),
                        record.PackageId is { } id && collections!.TryGetValue(id, out var inCollections) ? inCollections : null);
                if (_user is not null)
                    row.IsDisabled = !row.IsInstalled && _user.Disabled(record.FullName) is not null;
                row.IsHidden = _user?.IsHidden(record.PackageId) ?? false;
                row.Type = TypeOf(record, look);
                ApplyNote(row);
                _all.Add(row);
            }
        }
        _packageCount = 0;
        foreach (var package in _all.GroupBy(PackageKey, Text))
        {
            _packageCount++;
            var files = package.OrderByDescending(r => r.Version ?? -1).ToList();
            if (files.Count == 1)
                continue;
            foreach (var row in files)
                row.OtherVersions = files.Where(r => r != row).ToList();
        }
        var includeStored = UsedByIncludesStored;
        foreach (var row in _all)
            row.UsedByCount = _dependents.Count(row.Record, includeStored);
        HasKept = _all.Any(r => r.IsKept);
        RecountLocations();
        UpdateHealth();
        RecountCards();
        BuildFolderTree();
        Apply();
        UpdateRedoOffers(index);
        if (selectedPaths.Count > 0)
            Selection.Select(Rows.Where(r => selectedPaths.Contains(r.Path)));
        UpdateDetail();
    }

    /// <summary>
    /// For a package this section doesn't list (a dependency of a look that isn't a look itself):
    /// switches to the Library and opens it there.
    /// </summary>
    public Action<IndexRecord>? OpenInLibrary { get; set; }

    /// <summary>Asks the view to scroll a row into view after <see cref="Open"/>.</summary>
    public event EventHandler<PackageRowViewModel>? RevealRequested;

    /// <summary>
    /// Selects the row for a package (a dependency or used-by entry in the detail pane) and scrolls
    /// to it. If search, filters or the chosen folder hide it, they are cleared first.
    /// </summary>
    public void Open(IndexRecord record)
    {
        var row = _all.FirstOrDefault(r => Text.Equals(r.Path, record.Path))
            ?? _all.FirstOrDefault(r => record.FullName is not null && Text.Equals(r.Record.FullName, record.FullName));
        if (row is null)
        {
            if (OpenInLibrary is { } open)
            {
                Navigate(SectionKey);
                open(record);
            }
            return;
        }
        if (!Rows.Contains(row))
        {
            ClearAll();
            if (row.IsKept && !row.IsInstalled)
                ShowKept = true;
            // One row per package: an older version opens as its package's row.
            if (!Rows.Contains(row))
                row = Rows.FirstOrDefault(r => Text.Equals(PackageKey(r), PackageKey(row)));
            if (row is null)
                return;
        }
        Selection.Click(row, ctrl: false, shift: false);
        RevealRequested?.Invoke(this, row);
    }

    private void ClearAll()
    {
        _searchText = "";
        OnPropertyChanged(nameof(SearchText));
        if (_state.FolderView && _state.SelectedFolder is not null)
            SelectFolder(null);
        ClearFilters();
    }

    private void UpdateDetail(bool force = false)
    {
        // The selection model reports a change on every filter; keep the pane when it shows the same package.
        if (!force && Selection.Count == 1 && Detail is PackageDetailViewModel shown && shown.Row == Selection.SelectedItems[0])
            return;
        var leaving = (Detail as PackageDetailViewModel)?.NoteEditor;
        if (Selection.Count == 1)
            UpdateSortText(Selection.SelectedItems[0]);
        Detail = Selection.Count switch
        {
            0 => null,
            1 => new PackageDetailViewModel(Selection.SelectedItems[0], _graph, Open, CopyNamesCommand, ShowInExplorerCommand, this),
            _ => new SelectionDetailViewModel(Selection.Count, SelectedSize, CopyNamesCommand, this),
        };
        // D16-2: a note typed in the pane is saved when the pane moves to another package, not dropped.
        // After the new pane is set: the save re-filters the list, which comes back here.
        if (leaving is { IsDirty: true })
            leaving.Save();
    }

    /// <summary>An extra condition on top of search and filters, for callers that narrow the list; null for none.</summary>
    public void SetFilter(Func<PackageRowViewModel, bool>? filter)
    {
        _filter = filter;
        ApplyFilter();
    }

    /// <summary>
    /// Sorts by the column. The same column again flips the direction; a new column starts
    /// ascending. Ties fall back to creator, package and version.
    /// </summary>
    public void SortBy(string column)
    {
        if (SortKey(column) is null)
            return;
        _state.SortDescending = Text.Equals(_state.SortColumn, column) && !_state.SortDescending;
        _state.SortColumn = column;
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDescending));
        Apply();
    }

    /// <summary>Sorts everything once; typing in the search box then only filters the sorted list.</summary>
    private void Apply()
    {
        var key = SortKey(SortColumn)!;
        var ordered = _state.SortDescending ? _all.OrderByDescending(r => r, key) : _all.OrderBy(r => r, key);
        _sorted = ordered.ThenBy(r => r, ByName).ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var terms = _searchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var filtered = terms.Length == 0 && ActiveFilterCount == 0 && _filter is null && !IsFolderFiltered && (!HasKept || _state.ShowKept) && !HidesLooks;
        var matching = filtered ? _sorted : _sorted.Where(r => Matches(r, terms)).ToList();
        Rows = AllVersions ? matching : OnePerPackage(matching);
        TileRows = TileRow.Chunk(Rows, _gridColumns);
        Selection.SetItems(Rows);
        Summary = TotalCount == 0 ? $"No {_noun} yet"
            : Rows.Count == TotalCount ? $"{TotalCount:N0} {_noun}"
            : $"{Rows.Count:N0} of {TotalCount:N0} {_noun}";
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(NoMatches));
    }

    private bool Matches(PackageRowViewModel row, string[] terms)
    {
        if (_missingOnly && !row.HasMissingDependencies)
            return false;
        if (_unreadableOnly && !row.IsUnreadable)
            return false;
        if (_archiveFilter is { State: { } state } && row.ArchiveState != state)
            return false;
        if (_securityFilter is { } security && !security.Matches(row))
            return false;
        if (_favoritesOnly && !row.IsFavorite)
            return false;
        if (_notesOnly && !row.HasNote)
            return false;
        if (_disabledOnly && !row.IsDisabled)
            return false;
        if (_bloatOnly && !row.CanBeDebloated)
            return false;
        if (_ratingFilter is { } rating && row.Rating < rating.Min)
            return false;
        if (_tagFilter is not null && !row.HasTag(_tagFilter))
            return false;
        if (_collectionFilter is not null && !row.InCollection(_collectionFilter))
            return false;
        if (_statusFilter == NeedsReviewFilter && !row.NeedsReview)
            return false;
        // One row per package: a package is healthy only when none of its listed files needs review.
        if (_statusFilter == HealthyFilter && (AllVersions ? row.NeedsReview : _reviewKeys.Contains(PackageKey(row))))
            return false;
        if (!InScope(row))
            return false;
        if (IsFolderFiltered && !InSelectedFolder(row))
            return false;
        foreach (var term in terms)
        {
            if (!row.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return _filter?.Invoke(row) ?? true;
    }

    /// <summary>
    /// What the location filter lists: hidden looks left out while they are hidden, kept-only packages
    /// while the Keep folder isn't shown, and the unticked locations. The summary cards count these.
    /// </summary>
    private bool InScope(PackageRowViewModel row)
    {
        if (HidesLooks && row.IsHidden)
            return false;
        if (row.IsKept && !row.IsInstalled)
            return _state.ShowKept;
        return !IsLocationFiltered || row.Locations.Any(IsShown);
    }

    private void FiltersChanged()
    {
        RecountCards();
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(FiltersButtonText));
        UpdateChips();
        ApplyFilter();
    }

    private void UpdateChips()
    {
        Chips.Clear();
        if (IsLocationFiltered || _state.ShowKept)
        {
            var shown = ListedLocations.Where(IsShown).Select(PackageRowViewModel.LocationName).ToList();
            if (_state.ShowKept)
                shown.Add("Kept");
            var label = shown.Count == 0 ? "Location: none" : "Location: " + string.Join(", ", shown);
            Chips.Add(new FilterChip(label, new RelayCommand(ShowAllLocationsNow)));
        }
        if (_statusFilter is not null)
            Chips.Add(new FilterChip(_statusFilter == HealthyFilter ? "Healthy" : "Needs review", new RelayCommand(() => StatusFilter = null)));
        if (_missingOnly)
            Chips.Add(new FilterChip("Missing dependencies", new RelayCommand(() => MissingOnly = false)));
        if (_unreadableOnly)
            Chips.Add(new FilterChip("Unreadable", new RelayCommand(() => UnreadableOnly = false)));
        if (_archiveFilter is not null)
            Chips.Add(new FilterChip("Archive: " + _archiveFilter.Name.ToLowerInvariant(), new RelayCommand(() => ArchiveFilter = ArchiveFilters[0])));
        if (_securityFilter is not null)
            Chips.Add(new FilterChip("Security: " + _securityFilter.Name.ToLowerInvariant(), new RelayCommand(() => SecurityFilter = SecurityFilters[0])));
        if (_favoritesOnly)
            Chips.Add(new FilterChip("Favorites", new RelayCommand(() => FavoritesOnly = false)));
        if (_notesOnly)
            Chips.Add(new FilterChip("Has note", new RelayCommand(() => NotesOnly = false)));
        if (_disabledOnly)
            Chips.Add(new FilterChip("Archived by Var Manager", new RelayCommand(() => DisabledOnly = false)));
        if (_bloatOnly)
            Chips.Add(new FilterChip("Can be de-bloated", new RelayCommand(() => BloatOnly = false)));
        if (_ratingFilter is not null)
            Chips.Add(new FilterChip("Rating: " + _ratingFilter.Name, new RelayCommand(() => RatingFilter = RatingFilters[0])));
        if (_tagFilter is not null)
            Chips.Add(new FilterChip("Tag: " + _tagFilter, new RelayCommand(() => TagFilter = NameFilterOption.Any)));
        if (_collectionFilter is not null)
            Chips.Add(new FilterChip("Collection: " + _collectionFilter, new RelayCommand(() => CollectionFilter = NameFilterOption.Any)));
    }

    private void ClearFilters()
    {
        _missingOnly = _unreadableOnly = _favoritesOnly = _notesOnly = _disabledOnly = _bloatOnly = false;
        _statusFilter = null;
        OnPropertyChanged(nameof(StatusFilter));
        OnPropertyChanged(nameof(StatusFilterChoice));
        UpdateCardStates();
        OnPropertyChanged(nameof(NotesOnly));
        OnPropertyChanged(nameof(DisabledOnly));
        OnPropertyChanged(nameof(BloatOnly));
        _archiveFilter = null;
        _securityFilter = null;
        OnPropertyChanged(nameof(SecurityFilter));
        _ratingFilter = null;
        _tagFilter = null;
        _collectionFilter = null;
        OnPropertyChanged(nameof(TagFilter));
        OnPropertyChanged(nameof(CollectionFilter));
        OnPropertyChanged(nameof(ArchiveFilter));
        OnPropertyChanged(nameof(RatingFilter));
        OnPropertyChanged(nameof(FavoritesOnly));
        _state.HiddenLocations = null;
        _state.ShowKept = false;
        RaiseLocations();
        OnPropertyChanged(nameof(MissingOnly));
        OnPropertyChanged(nameof(UnreadableOnly));
        FiltersChanged();
    }

    private bool IsFolderFiltered => _state.FolderView && _state.SelectedFolder is not null;

    private bool InSelectedFolder(PackageRowViewModel row)
    {
        if (!row.IsInstalled)
            return false;
        var folder = FolderKey(row);
        var selected = _state.SelectedFolder!;
        if (Text.Equals(folder, selected))
            return true;
        return IncludeSubfolders
            && (selected.Length == 0 || folder.StartsWith(selected + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    private const string RootFolder = "(root)";

    /// <summary>The row's folder relative to AddonPackages, "" for the top.</summary>
    private static string FolderKey(PackageRowViewModel row) => row.Folder == RootFolder ? "" : row.Folder;

    /// <summary>
    /// Rebuilds the tree from the installed rows, keeping which folders were expanded. A remembered
    /// folder that no longer holds packages falls back to all packages.
    /// </summary>
    private void BuildFolderTree()
    {
        var firstBuild = _folderNodes.Count == 0;
        var expanded = new HashSet<string>(_folderNodes.Values.Where(n => n.IsExpanded).Select(n => n.Path!), Text);
        var all = new FolderNodeViewModel("All packages", null, OnFolderSelected) { Count = _all.Count };
        var addon = new FolderNodeViewModel("AddonPackages", "", OnFolderSelected) { IsExpanded = firstBuild || expanded.Contains("") };
        var nodes = new Dictionary<string, FolderNodeViewModel>(Text) { [""] = addon };

        foreach (var row in _all.Where(r => r.IsInstalled))
        {
            addon.Count++;
            var folder = FolderKey(row);
            if (folder.Length == 0)
                continue;
            var parent = addon;
            var path = "";
            foreach (var part in folder.Split(Path.DirectorySeparatorChar))
            {
                path = path.Length == 0 ? part : path + Path.DirectorySeparatorChar + part;
                if (!nodes.TryGetValue(path, out var node))
                {
                    node = new FolderNodeViewModel(part, path, OnFolderSelected) { IsExpanded = expanded.Contains(path) };
                    nodes[path] = node;
                    parent.Children.Add(node);
                }
                node.Count++;
                parent = node;
            }
        }
        foreach (var node in nodes.Values)
            node.Children.Sort((a, b) => Text.Compare(a.Name, b.Name));

        _folderNodes = nodes;
        if (_state.SelectedFolder is not null && !nodes.ContainsKey(_state.SelectedFolder))
        {
            _state.SelectedFolder = null;
            OnPropertyChanged(nameof(SelectedFolder));
            OnPropertyChanged(nameof(SortFolderText));
        }
        var selected = _state.SelectedFolder is null ? all : nodes[_state.SelectedFolder];
        selected.MarkSelected();
        // Open the way down to the remembered folder.
        for (var path = selected.Path; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
        {
            if (nodes.TryGetValue(Path.GetDirectoryName(path) ?? "", out var parent))
                parent.IsExpanded = true;
        }
        FolderTree = [all, addon];
    }

    private void OnFolderSelected(FolderNodeViewModel node)
    {
        foreach (var other in FolderTree.Take(1).Concat(_folderNodes.Values))
        {
            if (other != node && other.IsSelected)
                other.IsSelected = false;
        }
        if (Text.Equals(_state.SelectedFolder, node.Path))
            return;
        _state.SelectedFolder = node.Path;
        OnPropertyChanged(nameof(SelectedFolder));
        OnPropertyChanged(nameof(SortFolderText));
        ApplyFilter();
    }

    private bool IsShown(PackageLocation location) =>
        _state.HiddenLocations is not { Count: > 0 } hidden || !hidden.Contains(PackageRowViewModel.LocationName(location), Text);

    private void SetShown(PackageLocation location, bool shown)
    {
        if (IsShown(location) == shown)
            return;
        var name = PackageRowViewModel.LocationName(location);
        var hidden = _state.HiddenLocations ?? [];
        if (shown)
            hidden.RemoveAll(h => Text.Equals(h, name));
        else
            hidden.Add(name);
        _state.HiddenLocations = hidden.Count == 0 ? null : hidden;
        RaiseLocations();
        FiltersChanged();
    }

    private bool IsOnly(PackageLocation location) =>
        !_state.ShowKept && IsShown(location) && ListedLocations.Where(l => l != location).All(l => !IsShown(l));

    /// <summary>
    /// A preset button was pressed: show only <paramref name="only"/>, or everything when null. Unpressing
    /// a pressed preset changes nothing; the buttons work like a choice of one.
    /// </summary>
    private void SetPreset(bool value, PackageLocation? only)
    {
        if (value)
        {
            _state.HiddenLocations = only is { } keep
                ? ListedLocations.Where(l => l != keep).Select(PackageRowViewModel.LocationName).ToList()
                : null;
            _state.ShowKept = false;
            FiltersChanged();
        }
        RaiseLocations();
    }

    private void ShowAllLocationsNow()
    {
        _state.HiddenLocations = null;
        _state.ShowKept = false;
        RaiseLocations();
        FiltersChanged();
    }

    private void RaiseLocations()
    {
        OnPropertyChanged(nameof(ShowAddonPackages));
        OnPropertyChanged(nameof(ShowArchive));
        OnPropertyChanged(nameof(ShowInbox));
        OnPropertyChanged(nameof(IsLocationFiltered));
        OnPropertyChanged(nameof(ShowInstalledOnly));
        OnPropertyChanged(nameof(ShowArchivedOnly));
        OnPropertyChanged(nameof(ShowAllLocations));
        OnPropertyChanged(nameof(ShowKept));
        OnPropertyChanged(nameof(ShowKeptOnly));
        RefreshSubEntries();
    }

    private void UpdateGridColumns()
    {
        var columns = Math.Max(1, (int)Math.Floor((_gridWidth + TileGap) / (TileSize + TileGap)));
        if (columns == _gridColumns)
            return;
        _gridColumns = columns;
        OnPropertyChanged(nameof(GridColumns));
        TileRows = TileRow.Chunk(Rows, columns);
    }

    private static readonly IComparer<PackageRowViewModel> ByName = Comparer<PackageRowViewModel>.Create((a, b) =>
    {
        var c = Text.Compare(a.Creator, b.Creator);
        if (c == 0)
            c = Text.Compare(a.Package, b.Package);
        if (c == 0)
            c = Nullable.Compare(a.Version, b.Version);
        return c != 0 ? c : Text.Compare(a.Path, b.Path);
    });

    private static IComparer<PackageRowViewModel>? SortKey(string? column) => column switch
    {
        CreatorColumn => Comparer<PackageRowViewModel>.Create((a, b) => Text.Compare(a.Creator, b.Creator)),
        PackageColumn => Comparer<PackageRowViewModel>.Create((a, b) => Text.Compare(a.Package, b.Package)),
        TypeColumn => Comparer<PackageRowViewModel>.Create((a, b) => Text.Compare(a.TypeLabel, b.TypeLabel)),
        VersionColumn => Comparer<PackageRowViewModel>.Create((a, b) => Nullable.Compare(a.Version, b.Version)),
        SizeColumn => Comparer<PackageRowViewModel>.Create((a, b) => a.Size.CompareTo(b.Size)),
        FolderColumn => Comparer<PackageRowViewModel>.Create((a, b) => Text.Compare(a.Folder, b.Folder)),
        LocationColumn => Comparer<PackageRowViewModel>.Create((a, b) => Text.Compare(a.LocationText, b.LocationText)),
        DependenciesColumn => Comparer<PackageRowViewModel>.Create((a, b) => a.DependencyRank.CompareTo(b.DependencyRank)),
        ArchiveColumn => Comparer<PackageRowViewModel>.Create((a, b) => a.ArchiveRank.CompareTo(b.ArchiveRank)),
        // Possible malware first when ascending (U1-4).
        SecurityColumn => Comparer<PackageRowViewModel>.Create((a, b) => a.SecurityRank.CompareTo(b.SecurityRank)),
        PresetColumn => Comparer<PackageRowViewModel>.Create((a, b) => a.PresetRank.CompareTo(b.PresetRank)),
        // Favorites and the highest ratings first when ascending: that's what a click on the header is for.
        FavoriteColumn => Comparer<PackageRowViewModel>.Create((a, b) => b.IsFavorite.CompareTo(a.IsFavorite)),
        RatingColumn => Comparer<PackageRowViewModel>.Create((a, b) => b.Rating.CompareTo(a.Rating)),
        // The most used first when ascending (D18-6).
        UsedByColumn => Comparer<PackageRowViewModel>.Create((a, b) => b.UsedByCount.CompareTo(a.UsedByCount)),
        // Packages with a note first, then by the note (D16-2).
        NoteColumn => Comparer<PackageRowViewModel>.Create((a, b) =>
            b.HasNote.CompareTo(a.HasNote) is var c && c != 0 ? c : Text.Compare(a.Note, b.Note)),
        _ => null,
    };

    private static string FolderOf(string path, string? addonPackagesRoot)
    {
        var directory = Path.GetDirectoryName(path) ?? "";
        if (string.IsNullOrEmpty(addonPackagesRoot))
            return Path.GetFileName(directory);
        var relative = Path.GetRelativePath(addonPackagesRoot, directory);
        return relative == "." ? "(root)" : relative;
    }
}

/// <summary>One choice in the tag or collection filter; a null value keeps everything.</summary>
public sealed record NameFilterOption(string Name, string? Value)
{
    public static NameFilterOption Any { get; } = new("Any", null);

    public override string ToString() => Name;
}

/// <summary>
/// A tag or collection of the selection in the detail pane, with a button that takes all of the
/// selection out of it.
/// </summary>
public sealed record SelectionTagViewModel(string Tag, int Count, int Selected, ICommand RemoveCommand, bool IsCollection = false)
{
    /// <summary>"blonde", or "blonde · 2 of 3" when only some of the selection has it.</summary>
    public string Text => Count == Selected ? Tag : $"{Tag} · {Count:N0} of {Selected:N0}";

    public string RemoveName => IsCollection ? $"Remove from {Tag}" : $"Remove tag {Tag}";
}

/// <summary>A bulk group for Disable and Enable (D8-2): a creator, tag or collection.</summary>
public sealed record BulkGroup(string Kind, string Name)
{
    public static BulkGroup Creator(string name) => new("creator", name);

    public static BulkGroup Tag(string name) => new("tag", name);

    public static BulkGroup Collection(string name) => new("collection", name);

    /// <summary>The Pending screen's group: "Disable · creator Kestrel".</summary>
    public string Label(bool disable) => $"{(disable ? "Archive" : "Restore")} · {Kind} {Name}";
}

/// <summary>A menu item built from data: its header, and the command it runs with a parameter.</summary>
public sealed record MenuCommandItem(string Header, ICommand Command, object? Parameter);

/// <summary>U2-5: one choice in the status dropdown: a label and the summary cards' filter it sets; null for all.</summary>
public sealed record StatusFilterOption(string Name, string? Value)
{
    public override string ToString() => Name;
}

/// <summary>One choice in the rating filter: a label and the lowest rating it keeps; 0 keeps everything.</summary>
public sealed record RatingFilterOption(string Name, int Min)
{
    public override string ToString() => Name;
}

/// <summary>One choice in the archive filter: a label and the status it keeps; null keeps everything.</summary>
public sealed record ArchiveFilterOption(string Name, ArchiveState? State)
{
    /// <summary>The label, which is also what screen readers and UI Automation see for the item.</summary>
    public override string ToString() => Name;
}

/// <summary>One choice in the security filter (U1-4): a verdict, or every flagged package; neither keeps everything.</summary>
public sealed record SecurityFilterOption(string Name, SecurityVerdict? Verdict, bool Flagged = false)
{
    public bool Matches(PackageRowViewModel row) => Flagged ? row.IsSecurityFlagged : Verdict is null || row.SecurityVerdict == Verdict;

    /// <summary>The label, which is also what screen readers and UI Automation see for the item.</summary>
    public override string ToString() => Name;
}
