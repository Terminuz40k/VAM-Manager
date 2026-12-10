using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Strip;

namespace VarManager.App.Sections;

/// <summary>
/// The missing dependency report (docs/SPEC.md, "Library report"): every package reference that
/// installed packages need but nothing in AddonPackages satisfies, most-needed first. Selecting one
/// lists the packages that need it in the detail pane; they open in the Library.
/// </summary>
public sealed class MissingSectionViewModel : SectionViewModel
{
    public const string SectionKey = "missing";

    private readonly Action<IndexRecord> _openInLibrary;
    private readonly Func<IReadOnlyList<IndexRecord>, Task<string>>? _restore;
    private readonly Func<MissingDependency, Task<string>>? _strip;
    private string? _notice;
    private bool _isStaging;
    private IReadOnlyList<MissingRowViewModel> _all = [];
    private IReadOnlyList<MissingRowViewModel> _rows = [];
    private MissingRowViewModel? _selected;
    private string _searchText = "";

    /// <param name="openInLibrary">Shows a package in the Library; the section switches there first.</param>
    /// <param name="restore">Stages archive copies into AddonPackages and returns what happened; null hides Restore.</param>
    /// <param name="strip">Stages stripping the dependency from every package that lists it (D11-4); null hides it.</param>
    public MissingSectionViewModel(
        Action<IndexRecord> openInLibrary,
        Func<IReadOnlyList<IndexRecord>, Task<string>>? restore = null,
        Func<MissingDependency, Task<string>>? strip = null)
        : base(SectionKey, "Missing dependencies", "")
    {
        Description = "Packages your installed packages need that nothing in AddonPackages provides. VaM marks those packages red.";
        _openInLibrary = openInLibrary;
        _restore = restore;
        _strip = strip;
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        RestoreAllCommand = new RelayCommand(() => _ = RestoreAsync(Restorable(_rows)), () => CanRestoreAll);
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
        OpenPendingCommand = new RelayCommand(() => Navigate(PendingSectionViewModel.SectionKey));
    }

    /// <summary>Restores every shown dependency that the archive holds.</summary>
    public System.Windows.Input.ICommand RestoreAllCommand { get; }

    public System.Windows.Input.ICommand DismissNoticeCommand { get; }

    public System.Windows.Input.ICommand OpenPendingCommand { get; }

    public bool CanRestoreAll => _restore is not null && !_isStaging && Restorable(_rows).Count > 0;

    /// <summary>"Restore 37 from archive".</summary>
    public string RestoreAllText => $"Restore {Restorable(_rows).Count:N0} from archive";

    /// <summary>What the last restore staged, shown above the list until dismissed.</summary>
    protected override void ShowNotice(string text) => Notice = text;

    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
                OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => _notice is not null;

    /// <summary>Stages archive copies of the given dependencies and shows what happened.</summary>
    public async Task RestoreAsync(IReadOnlyList<IndexRecord> copies)
    {
        if (_restore is null || _isStaging || copies.Count == 0)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Notice = await _restore(copies);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Stages stripping a missing dependency from every package that lists it, and shows what happened.</summary>
    public async Task StripAsync(MissingDependency missing)
    {
        if (_strip is null || _isStaging)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Notice = await _strip(missing);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    private static IReadOnlyList<IndexRecord> Restorable(IEnumerable<MissingRowViewModel> rows) =>
        rows.Select(r => r.Missing.AvailableElsewhere).OfType<IndexRecord>().Where(r => r.Location == PackageLocation.Archive)
            .DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<MissingRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public MissingRowViewModel? SelectedRow
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
                Detail = value is null ? null : new MissingDetailViewModel(value, Open, _restore is null ? null : copy => _ = RestoreAsync([copy]),
                    _strip is null ? null : missing => _ = StripAsync(missing));
        }
    }

    /// <summary>Filters on the dependency and on the packages that need it; every word must match.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? ""))
                ApplyFilter();
        }
    }

    public System.Windows.Input.ICommand ClearSearchCommand { get; }

    /// <summary>"412 missing · needed by 1,030 packages · 37 in the archive".</summary>
    public string Summary
    {
        get
        {
            if (_all.Count == 0)
                return "No missing dependencies";
            var needers = _all.SelectMany(r => r.Missing.NeededBy).Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var elsewhere = _all.Count(r => r.Missing.AvailableElsewhere is not null);
            var shown = _rows.Count == _all.Count ? $"{_all.Count:N0} missing" : $"{_rows.Count:N0} of {_all.Count:N0} missing";
            var text = $"{shown} · needed by {needers:N0} {(needers == 1 ? "package" : "packages")}";
            return elsewhere == 0 ? text : $"{text} · {elsewhere:N0} in the archive or inbox";
        }
    }

    public bool IsEmpty => _all.Count == 0;

    /// <summary>Rebuilds the report from the index; the selected dependency is kept if it is still missing.</summary>
    public void Load(PackageIndex index)
    {
        var selected = _selected?.Name;
        _all = new DependencyGraph(index).MissingReport().Select(m => new MissingRowViewModel(m)).ToList();
        OnPropertyChanged(nameof(IsEmpty));
        ApplyFilter();
        SelectedRow = selected is null ? null : _rows.FirstOrDefault(r => string.Equals(r.Name, selected, StringComparison.OrdinalIgnoreCase));
    }

    private void Open(IndexRecord record)
    {
        Navigate(LibrarySectionViewModel.SectionKey);
        _openInLibrary(record);
    }

    private void ApplyFilter()
    {
        var terms = _searchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Rows = terms.Length == 0 ? _all : _all.Where(r => terms.All(t => r.Matches(t))).ToList();
        if (_selected is not null && !_rows.Contains(_selected))
            SelectedRow = null;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(RestoreAllText));
        RelayCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One missing dependency in the report.</summary>
public sealed class MissingRowViewModel
{
    public MissingRowViewModel(MissingDependency missing)
    {
        Missing = missing;
    }

    public MissingDependency Missing { get; }

    public string Name => Missing.Reference;

    public int NeededByCount => Missing.NeededBy.Count;

    /// <summary>"In archive", "In inbox", or empty when only the Hub (or nobody) has it.</summary>
    public string Available => Missing.AvailableElsewhere?.Location switch
    {
        PackageLocation.Archive => "In archive",
        PackageLocation.Inbox => "In inbox",
        PackageLocation.Keep => "In Keep folder",
        _ => "",
    };

    public bool Matches(string term) =>
        Missing.Reference.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Missing.NeededBy.Any(r => (r.FullName ?? r.Path).Contains(term, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The detail pane for a missing dependency: where a copy is, and who needs it.</summary>
public sealed class MissingDetailViewModel
{
    public MissingDetailViewModel(MissingRowViewModel row, Action<IndexRecord> open, Action<IndexRecord>? restore = null, Action<MissingDependency>? strip = null)
    {
        Row = row;
        NeededBy = row.Missing.NeededBy
            .OrderBy(r => r.FullName ?? r.Path, StringComparer.OrdinalIgnoreCase)
            .Select(r => new PackageLinkViewModel(r.FullName ?? System.IO.Path.GetFileName(r.Path), "", PackageLinkState.Installed, new RelayCommand(() => open(r))))
            .ToList();
        var elsewhere = row.Missing.AvailableElsewhere;
        if (elsewhere is not null)
            Copy = new PackageLinkViewModel(elsewhere.FullName ?? System.IO.Path.GetFileName(elsewhere.Path), row.Available, PackageLinkState.Elsewhere, new RelayCommand(() => open(elsewhere)));
        if (elsewhere is { Location: PackageLocation.Archive } && restore is not null)
            RestoreCommand = new RelayCommand(() => restore(elsewhere));
        StrippableCount = row.Missing.NeededBy.Count(r => BulkStrip.TopLevelName(r, row.Name) is not null);
        if (strip is not null && StrippableCount > 0)
            StripCommand = new RelayCommand(() => strip(row.Missing));
    }

    /// <summary>Stages stripping it from every package that lists it (D11-4); null when none can be stripped.</summary>
    public System.Windows.Input.ICommand? StripCommand { get; }

    public bool CanStrip => StripCommand is not null;

    /// <summary>How many of the packages that need it list it themselves (not only nested under another dependency).</summary>
    public int StrippableCount { get; }

    /// <summary>"Strip from 12 packages".</summary>
    public string StripText => StrippableCount == 1 ? "Strip from 1 package" : $"Strip from {StrippableCount:N0} packages";

    /// <summary>What stripping does, and how many packages only have it nested.</summary>
    public string StripNote
    {
        get
        {
            var text = "Removes it from each package's meta.json so VaM stops reporting it, through the Pending screen. Your strip settings apply.";
            var nested = NeededBy.Count - StrippableCount;
            return nested switch
            {
                0 => text,
                1 => $"{text} 1 more only has it nested under another dependency; strip that one from its detail pane.",
                _ => $"{text} {nested:N0} more only have it nested under another dependency; strip that one from their detail pane.",
            };
        }
    }

    /// <summary>Stages the archive copy into AddonPackages; null when there is no archive copy.</summary>
    public System.Windows.Input.ICommand? RestoreCommand { get; }

    public bool CanRestore => RestoreCommand is not null;

    /// <summary>What can be done with the copy.</summary>
    public string CopyNote => Row.Missing.AvailableElsewhere?.Location switch
    {
        PackageLocation.Inbox => "It is in the inbox: import it from there.",
        PackageLocation.Keep => "It is in the Keep folder: move it back from there.",
        _ => "Restoring copies it into AddonPackages; the archive keeps its copy.",
    };

    public MissingRowViewModel Row { get; }

    public string Title => Row.Name;

    /// <summary>"Not in AddonPackages · a copy is in the archive" and so on.</summary>
    public string Subtitle => Copy is null
        ? "Not in AddonPackages, the archive or the inbox"
        : $"Not in AddonPackages · {Row.Available.ToLowerInvariant()}";

    /// <summary>The archive or inbox copy that would satisfy it; null when there is none.</summary>
    public PackageLinkViewModel? Copy { get; }

    public bool HasCopy => Copy is not null;

    public string NeededByHeader => $"Needed by · {NeededBy.Count:N0}";

    public IReadOnlyList<PackageLinkViewModel> NeededBy { get; }
}
