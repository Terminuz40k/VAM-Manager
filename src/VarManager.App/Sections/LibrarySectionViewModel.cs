using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Selection;
using VarManager.App.Shell;
using VarManager.App.Thumbnails;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Sections;

/// <summary>
/// The Library section: every package in AddonPackages, the archive and the inbox as a sortable
/// grid or list with the shared selection model (docs/UI.md, "Library view"), searchable on
/// creator and package name and filterable by location, folder, missing dependencies and
/// unreadable. A full name that is in several places is one row (one per AddonPackages copy).
/// </summary>
public sealed class LibrarySectionViewModel : SectionViewModel, ISelectionSource
{
    public const string SectionKey = "library";

    public const string CreatorColumn = "creator";
    public const string PackageColumn = "package";
    public const string VersionColumn = "version";
    public const string SizeColumn = "size";
    public const string FolderColumn = "folder";
    public const string LocationColumn = "location";
    public const string DependenciesColumn = "dependencies";

    public const string GridMode = "grid";
    public const string ListMode = "list";
    public const double MinTileSize = 120;
    public const double MaxTileSize = 320;
    public const double DefaultTileSize = 170;

    /// <summary>Space between tiles, right and below each one.</summary>
    public const double TileGap = 12;

    private static readonly StringComparer Text = StringComparer.OrdinalIgnoreCase;

    private readonly ListViewState _state;
    private readonly Func<string?> _addonPackagesRoot;
    private readonly Func<IndexRecord, ThumbnailViewModel>? _thumbnails;
    private List<PackageRowViewModel> _all = [];
    private List<PackageRowViewModel> _sorted = [];
    private string _searchText = "";
    private bool _missingOnly;
    private bool _unreadableOnly;
    private string? _folderFilter;
    private IReadOnlyList<string> _folders = [];
    private IReadOnlyList<PackageRowViewModel> _rows = [];
    private Func<PackageRowViewModel, bool>? _filter;
    private string _summary = "No packages yet";
    private IReadOnlyList<TileRow> _tileRows = [];
    private double _gridWidth;
    private int _gridColumns = 1;

    public LibrarySectionViewModel(
        ListViewState state,
        Func<string?> addonPackagesRoot,
        Action<string>? copyText = null,
        Action<string>? showInExplorer = null,
        Func<IndexRecord, ThumbnailViewModel>? thumbnails = null)
        : base(SectionKey, "Library", "")
    {
        _state = state;
        _addonPackagesRoot = addonPackagesRoot;
        _thumbnails = thumbnails;
        if (SortKey(_state.SortColumn) is null)
            _state.SortColumn = CreatorColumn;

        _state.TileSize = Math.Clamp(_state.TileSize ?? DefaultTileSize, MinTileSize, MaxTileSize);
        Selection.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(ShowAllCheckboxes));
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
    }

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

    /// <summary>Only packages in this AddonPackages subfolder ("(root)" for the top); null for any.</summary>
    public string? FolderFilter
    {
        get => _folderFilter;
        set
        {
            if (SetProperty(ref _folderFilter, string.IsNullOrEmpty(value) || value == AnyFolder ? null : value))
                FiltersChanged();
        }
    }

    public const string AnyFolder = "Any folder";

    /// <summary>"Any folder" followed by the folders packages are in.</summary>
    public IReadOnlyList<string> FolderChoices => _folders;

    /// <summary>The active filters as removable chips (the search box is not a chip).</summary>
    public ObservableCollection<FilterChip> Chips { get; } = [];

    public int ActiveFilterCount =>
        (_missingOnly ? 1 : 0) + (_unreadableOnly ? 1 : 0) + (_folderFilter is null ? 0 : 1) + (IsLocationFiltered ? 1 : 0);

    /// <summary>"Filters" or "Filters · 2".</summary>
    public string FiltersButtonText => ActiveFilterCount == 0 ? "Filters" : $"Filters · {ActiveFilterCount}";

    public ICommand ClearFiltersCommand { get; }

    public event EventHandler? SelectionChanged;

    public SelectionModel<PackageRowViewModel> Selection { get; } = new();

    /// <summary>The visible rows, sorted. Replaced as a whole on reload, sort and filter.</summary>
    public IReadOnlyList<PackageRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public int TotalCount => _all.Count;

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

    public int SelectedCount => Selection.Count;

    public long SelectedSize => Selection.SelectedItems.Sum(r => r.Size);

    /// <summary>Rebuilds the rows from the index; the selection is kept by file path.</summary>
    public void Load(PackageIndex index)
    {
        var selectedPaths = new HashSet<string>(Selection.SelectedItems.Select(r => r.Path), Text);
        var graph = new DependencyGraph(index);
        var root = _addonPackagesRoot();
        _all = [];
        foreach (var group in index.Records.GroupBy(r => r.FullName ?? r.Path, Text))
        {
            var locations = group.Select(r => r.Location).Distinct().Order().ToList();
            var installed = group.Where(r => r.Location == PackageLocation.AddonPackages).ToList();
            var shown = installed.Count > 0
                ? installed
                : [group.OrderBy(r => r.Location == PackageLocation.Archive ? 0 : 1).First()];
            foreach (var record in shown)
            {
                var folder = record.Location == PackageLocation.AddonPackages ? FolderOf(record.Path, root) : "";
                _all.Add(new PackageRowViewModel(record, folder, graph.MissingDependencies(record).Count, _thumbnails, locations));
            }
        }
        _folders = [AnyFolder, .. _all.Select(r => r.Folder).Where(f => f.Length > 0).Distinct(Text).Order(Text)];
        OnPropertyChanged(nameof(FolderChoices));
        if (_folderFilter is not null && !_folders.Contains(_folderFilter, Text))
        {
            _folderFilter = null;
            OnPropertyChanged(nameof(FolderFilter));
            UpdateChips();
        }
        Apply();
        if (selectedPaths.Count > 0)
            Selection.Select(Rows.Where(r => selectedPaths.Contains(r.Path)));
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
        var filtered = terms.Length == 0 && ActiveFilterCount == 0 && _filter is null;
        Rows = filtered ? _sorted : _sorted.Where(r => Matches(r, terms)).ToList();
        TileRows = TileRow.Chunk(Rows, _gridColumns);
        Selection.SetItems(Rows);
        Summary = TotalCount == 0 ? "No packages yet"
            : Rows.Count == TotalCount ? $"{TotalCount:N0} packages"
            : $"{Rows.Count:N0} of {TotalCount:N0} packages";
        OnPropertyChanged(nameof(TotalCount));
    }

    private bool Matches(PackageRowViewModel row, string[] terms)
    {
        if (_missingOnly && !row.HasMissingDependencies)
            return false;
        if (_unreadableOnly && !row.IsUnreadable)
            return false;
        if (_folderFilter is not null && !Text.Equals(row.Folder, _folderFilter))
            return false;
        if (IsLocationFiltered && !row.Locations.Any(IsShown))
            return false;
        foreach (var term in terms)
        {
            if (!row.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return _filter?.Invoke(row) ?? true;
    }

    private void FiltersChanged()
    {
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(FiltersButtonText));
        UpdateChips();
        ApplyFilter();
    }

    private void UpdateChips()
    {
        Chips.Clear();
        if (IsLocationFiltered)
        {
            var shown = Enum.GetValues<PackageLocation>().Where(IsShown).Select(PackageRowViewModel.LocationName).ToList();
            var label = shown.Count == 0 ? "Location: none" : "Location: " + string.Join(", ", shown);
            Chips.Add(new FilterChip(label, new RelayCommand(ShowAllLocations)));
        }
        if (_folderFilter is not null)
            Chips.Add(new FilterChip($"Folder: {_folderFilter}", new RelayCommand(() => FolderFilter = null)));
        if (_missingOnly)
            Chips.Add(new FilterChip("Missing dependencies", new RelayCommand(() => MissingOnly = false)));
        if (_unreadableOnly)
            Chips.Add(new FilterChip("Unreadable", new RelayCommand(() => UnreadableOnly = false)));
    }

    private void ClearFilters()
    {
        _missingOnly = _unreadableOnly = false;
        _folderFilter = null;
        _state.HiddenLocations = null;
        RaiseLocations();
        OnPropertyChanged(nameof(MissingOnly));
        OnPropertyChanged(nameof(UnreadableOnly));
        OnPropertyChanged(nameof(FolderFilter));
        FiltersChanged();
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

    private void ShowAllLocations()
    {
        _state.HiddenLocations = null;
        RaiseLocations();
        FiltersChanged();
    }

    private void RaiseLocations()
    {
        OnPropertyChanged(nameof(ShowAddonPackages));
        OnPropertyChanged(nameof(ShowArchive));
        OnPropertyChanged(nameof(ShowInbox));
        OnPropertyChanged(nameof(IsLocationFiltered));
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
        VersionColumn => Comparer<PackageRowViewModel>.Create((a, b) => Nullable.Compare(a.Version, b.Version)),
        SizeColumn => Comparer<PackageRowViewModel>.Create((a, b) => a.Size.CompareTo(b.Size)),
        FolderColumn => Comparer<PackageRowViewModel>.Create((a, b) => Text.Compare(a.Folder, b.Folder)),
        LocationColumn => Comparer<PackageRowViewModel>.Create((a, b) => Text.Compare(a.LocationText, b.LocationText)),
        DependenciesColumn => Comparer<PackageRowViewModel>.Create((a, b) => a.DependencyRank.CompareTo(b.DependencyRank)),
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
