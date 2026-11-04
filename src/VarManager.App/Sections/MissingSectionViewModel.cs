using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Index;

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
    private IReadOnlyList<MissingRowViewModel> _all = [];
    private IReadOnlyList<MissingRowViewModel> _rows = [];
    private MissingRowViewModel? _selected;
    private string _searchText = "";

    /// <param name="openInLibrary">Shows a package in the Library; the section switches there first.</param>
    public MissingSectionViewModel(Action<IndexRecord> openInLibrary)
        : base(SectionKey, "Missing dependencies", "")
    {
        _openInLibrary = openInLibrary;
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
    }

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
                Detail = value is null ? null : new MissingDetailViewModel(value, Open);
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
        _ => "",
    };

    public bool Matches(string term) =>
        Missing.Reference.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Missing.NeededBy.Any(r => (r.FullName ?? r.Path).Contains(term, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The detail pane for a missing dependency: where a copy is, and who needs it.</summary>
public sealed class MissingDetailViewModel
{
    public MissingDetailViewModel(MissingRowViewModel row, Action<IndexRecord> open)
    {
        Row = row;
        NeededBy = row.Missing.NeededBy
            .OrderBy(r => r.FullName ?? r.Path, StringComparer.OrdinalIgnoreCase)
            .Select(r => new PackageLinkViewModel(r.FullName ?? System.IO.Path.GetFileName(r.Path), "", PackageLinkState.Installed, new RelayCommand(() => open(r))))
            .ToList();
        var elsewhere = row.Missing.AvailableElsewhere;
        if (elsewhere is not null)
            Copy = new PackageLinkViewModel(elsewhere.FullName ?? System.IO.Path.GetFileName(elsewhere.Path), row.Available, PackageLinkState.Elsewhere, new RelayCommand(() => open(elsewhere)));
    }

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
