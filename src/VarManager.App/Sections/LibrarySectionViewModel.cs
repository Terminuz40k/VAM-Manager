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
/// The Library section: every package file in AddonPackages as a sortable list with the shared
/// selection model (docs/UI.md, "Library view"). Search and filters (D3-2) plug in through
/// <see cref="SetFilter"/>.
/// </summary>
public sealed class LibrarySectionViewModel : SectionViewModel, ISelectionSource
{
    public const string SectionKey = "library";

    public const string CreatorColumn = "creator";
    public const string PackageColumn = "package";
    public const string VersionColumn = "version";
    public const string SizeColumn = "size";
    public const string FolderColumn = "folder";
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
    }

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
        _all = index.In(PackageLocation.AddonPackages)
            .Select(r => new PackageRowViewModel(r, FolderOf(r.Path, root), graph.MissingDependencies(r).Count, _thumbnails))
            .ToList();
        Apply();
        if (selectedPaths.Count > 0)
            Selection.Select(Rows.Where(r => selectedPaths.Contains(r.Path)));
    }

    /// <summary>Shows only the rows that match (search and filters, D3-2); null shows all.</summary>
    public void SetFilter(Func<PackageRowViewModel, bool>? filter)
    {
        _filter = filter;
        Apply();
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

    private void Apply()
    {
        IEnumerable<PackageRowViewModel> rows = _filter is null ? _all : _all.Where(_filter);
        var key = SortKey(SortColumn)!;
        var ordered = _state.SortDescending ? rows.OrderByDescending(r => r, key) : rows.OrderBy(r => r, key);
        Rows = ordered.ThenBy(r => r, ByName).ToList();
        TileRows = TileRow.Chunk(Rows, _gridColumns);
        Selection.SetItems(Rows);
        Summary = TotalCount == 0 ? "No packages yet"
            : Rows.Count == TotalCount ? $"{TotalCount:N0} packages"
            : $"{Rows.Count:N0} of {TotalCount:N0} packages";
        OnPropertyChanged(nameof(TotalCount));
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
