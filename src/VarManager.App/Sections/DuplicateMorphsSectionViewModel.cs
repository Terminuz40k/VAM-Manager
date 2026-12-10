using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Morphs;

namespace VarManager.App.Sections;

/// <summary>
/// Tools › Duplicate morphs (D18-2): morphs VaM lists more than once because several installed
/// packages bundle them, the same shape under other names, and the packages that load their morphs
/// at every startup (preload morphs), most morphs first. Worked out off the UI thread when the
/// screen is shown, with progress and Cancel; again after a Refresh. Changes nothing on disk:
/// Send to de-bloat stages through the D12 flow and the Pending screen.
/// </summary>
public sealed class DuplicateMorphsSectionViewModel : SectionViewModel
{
    public const string SectionKey = "duplicate-morphs";

    public const int ShowSameName = 0;
    public const int ShowSameContent = 1;
    public const int ShowStartup = 2;

    public static IReadOnlyList<string> ShowOptions { get; } =
        ["Same name in several packages", "Same shape under other names", "Preload at startup"];

    private readonly Func<IProgress<MorphScanProgress>, CancellationToken, Task<DuplicateMorphReport>> _run;
    private readonly Action<IndexRecord> _openInLibrary;
    private readonly Func<IReadOnlyList<IndexRecord>, Task<string>>? _stageDebloat;
    private DuplicateMorphReport? _report;
    private CancellationTokenSource? _cancel;
    private bool _stale = true;
    private bool _isRunning;
    private bool _isStaging;
    private bool _wasCancelled;
    private string? _error;
    private string _progressText = "";
    private double _progressValue;
    private string? _notice;
    private int _show;
    private string _searchText = "";
    private IReadOnlyList<MorphNameRowViewModel> _nameRows = [];
    private IReadOnlyList<MorphContentRowViewModel> _contentRows = [];
    private IReadOnlyList<MorphPackageRowViewModel> _packageRows = [];
    private object? _selected;

    /// <param name="run">Builds the report off the UI thread, reporting progress; cancellable.</param>
    /// <param name="openInLibrary">Shows a package in the Library; the section switches there first.</param>
    /// <param name="stageDebloat">Stages de-bloat (D12) for these packages and says what happened; null hides it.</param>
    public DuplicateMorphsSectionViewModel(
        Func<IProgress<MorphScanProgress>, CancellationToken, Task<DuplicateMorphReport>> run,
        Action<IndexRecord> openInLibrary,
        Func<IReadOnlyList<IndexRecord>, Task<string>>? stageDebloat = null)
        : base(SectionKey, "Duplicate morphs", "")
    {
        Description = "Morphs that several installed packages bundle, and packages that load all their morphs at every startup.";
        _run = run;
        _openInLibrary = openInLibrary;
        _stageDebloat = stageDebloat;
        CheckCommand = new RelayCommand(() => _ = LoadAsync(), () => !_isRunning);
        CancelCommand = new RelayCommand(Cancel, () => _isRunning);
        SendAllCommand = new RelayCommand(() => _ = SendAsync(_report?.DebloatCandidates() ?? []), () => CanSendAll);
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
        OpenPendingCommand = new RelayCommand(() => Navigate(PendingSectionViewModel.SectionKey));
    }

    public string OriginalRule => DuplicateMorphFinder.OriginalRule;

    public DuplicateMorphReport? Report => _report;

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(ShowResults));
                OnPropertyChanged(nameof(IsEmpty));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    /// <summary>0 to 1 within the current step.</summary>
    public double ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public bool ShowResults => !_isRunning && _report is not null;

    /// <summary>Re-reads the packages that changed and compares again.</summary>
    public ICommand CheckCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand ClearSearchCommand { get; }

    public ICommand DismissNoticeCommand { get; }

    public ICommand OpenPendingCommand { get; }

    /// <summary>Stages de-bloat for every package holding an identical copy of an original elsewhere.</summary>
    public ICommand SendAllCommand { get; }

    public bool HasDebloat => _stageDebloat is not null;

    public bool CanSendAll => _stageDebloat is not null && !_isStaging && !_isRunning && _report is not null && _report.DebloatCandidates().Count > 0;

    public string SendAllText
    {
        get
        {
            var n = _report?.DebloatCandidates().Count ?? 0;
            return n == 1 ? "Send identical copies in 1 package to de-bloat" : $"Send identical copies in {n:N0} packages to de-bloat";
        }
    }

    /// <summary>"1,240 morphs in 310 installed packages · 18 names listed more than once (23 extra copies) · of those names: 15 byte-identical in every copy, 3 with different contents · …".</summary>
    public string Summary
    {
        get
        {
            if (_report is not { } r)
                return _wasCancelled ? "Check cancelled. Press Check again to finish it." : _error ?? "";
            var parts = new List<string>
            {
                $"{Plural(r.TotalMorphs, "morph", "morphs")} in {Plural(r.Packages.Count, "installed package", "installed packages")}",
                $"{Plural(r.SameName.Count, "name listed more than once", "names listed more than once")} ({Plural(r.ExtraCopies, "extra copy", "extra copies")})",
                $"of those names: {r.IdenticalGroups:N0} byte-identical in every copy, {r.DifferentContentGroups:N0} with different contents",
                $"{Plural(r.SameContent.Count, "shape", "shapes")} under more than one name",
                $"{Plural(r.PreloadPackages, "package preloads", "packages preload")} {Plural(r.PreloadMorphs, "morph", "morphs")} at every startup",
            };
            if (r.Problems.Count > 0)
                parts.Add($"{Plural(r.Problems.Count, "package", "packages")} couldn't be opened");
            if (r.UsedByOthers().Count is var used and > 0)
                parts.Add($"{Plural(used, "package", "packages")} with identical copies not sent to de-bloat: used by other packages");
            return string.Join(" · ", parts);
        }
    }

    public int Show
    {
        get => _show;
        set
        {
            if (SetProperty(ref _show, Math.Clamp(value, 0, ShowOptions.Count - 1)))
            {
                SelectedItem = null;
                OnPropertyChanged(nameof(IsSameName));
                OnPropertyChanged(nameof(IsSameContent));
                OnPropertyChanged(nameof(IsStartup));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(EmptyTitle));
                OnPropertyChanged(nameof(EmptyText));
            }
        }
    }

    public bool IsSameName => _show == ShowSameName;

    public bool IsSameContent => _show == ShowSameContent;

    public bool IsStartup => _show == ShowStartup;

    /// <summary>Filters on morph names and package names; every word must match.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? ""))
                ApplyFilter();
        }
    }

    public IReadOnlyList<MorphNameRowViewModel> NameRows
    {
        get => _nameRows;
        private set => SetProperty(ref _nameRows, value);
    }

    public IReadOnlyList<MorphContentRowViewModel> ContentRows
    {
        get => _contentRows;
        private set => SetProperty(ref _contentRows, value);
    }

    public IReadOnlyList<MorphPackageRowViewModel> PackageRows
    {
        get => _packageRows;
        private set => SetProperty(ref _packageRows, value);
    }

    /// <summary>The selected row of the list shown; the detail pane shows its copies or package.</summary>
    public object? SelectedItem
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;
            Detail = value switch
            {
                MorphNameRowViewModel row => new MorphGroupDetailViewModel(row.Title, row.Subtitle, row.Group.Copies, Open,
                    _stageDebloat is null ? null : () => _report?.DebloatCandidates([row.Group]) ?? [], records => _ = SendAsync(records), () => !_isStaging),
                MorphContentRowViewModel row => MorphGroupDetailViewModel.SameShape(row.Names, row.Subtitle, row.Group.Copies, Open),
                MorphPackageRowViewModel row => new MorphPackageDetailViewModel(row, Open),
                _ => null,
            };
        }
    }

    public bool IsEmpty => ShowResults && _show switch
    {
        ShowSameName => _nameRows.Count == 0,
        ShowSameContent => _contentRows.Count == 0,
        _ => _packageRows.Count == 0,
    };

    public string EmptyTitle => _show switch
    {
        ShowSameName => "No morph listed twice",
        ShowSameContent => "No shape under two names",
        _ => "No installed package has morphs",
    };

    public string EmptyText => string.IsNullOrWhiteSpace(_searchText)
        ? _show switch
        {
            ShowSameName => "Every morph name VaM lists comes from one package.",
            ShowSameContent => "No morph file is byte-identical to one under another name.",
            _ => "Nothing loads morphs at startup.",
        }
        : "Nothing matches the search.";

    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
                OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => !string.IsNullOrEmpty(_notice);

    protected override void ShowNotice(string text) => Notice = text;

    /// <summary>The index changed: the report is worked out again next time the screen is shown (now, if it is).</summary>
    public void Invalidate()
    {
        _stale = true;
        if (IsSelected)
            _ = LoadAsync();
    }

    public override void OnActivated()
    {
        base.OnActivated();
        if (_stale && !_isRunning)
            _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        _cancel?.Cancel();
        var cancel = _cancel = new CancellationTokenSource();
        _stale = false;
        _wasCancelled = false;
        _error = null;
        IsRunning = true;
        ProgressValue = 0;
        ProgressText = "Reading installed packages…";
        var progress = new Progress<MorphScanProgress>(p =>
        {
            if (cancel != _cancel)
                return;
            ProgressValue = p.Total == 0 ? 1 : (double)p.Done / p.Total;
            ProgressText = p.Phase == MorphScanProgress.Reading
                ? $"Reading morphs: {p.Done:N0} of {p.Total:N0} packages"
                : $"Comparing copies: {p.Done:N0} of {p.Total:N0} packages";
        });
        try
        {
            var report = await _run(progress, cancel.Token);
            if (cancel != _cancel)
                return;
            SetReport(report);
        }
        catch (OperationCanceledException)
        {
            if (cancel != _cancel)
                return;
            _wasCancelled = true;
            _stale = true;
            SetReport(null);
        }
        catch (Exception ex)
        {
            // Anything else (an AggregateException from the parallel read, a bug) is shown, never left to fault silently.
            if (cancel != _cancel)
                return;
            var cause = ex is AggregateException aggregate ? aggregate.Flatten().InnerExceptions.FirstOrDefault() ?? ex : ex;
            if (cause is OperationCanceledException)
            {
                _wasCancelled = true;
                _stale = true;
                SetReport(null);
                return;
            }
            _error = $"The check stopped: {cause.Message}";
            _stale = true;
            SetReport(null);
        }
        finally
        {
            if (cancel == _cancel)
                IsRunning = false;
        }
    }

    public void Cancel() => _cancel?.Cancel();

    private void SetReport(DuplicateMorphReport? report)
    {
        var selected = _selected;
        _report = report;
        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(SendAllText));
        OnPropertyChanged(nameof(ShowResults));
        ApplyFilter();
        SelectedItem = selected switch
        {
            MorphNameRowViewModel row => _nameRows.FirstOrDefault(r => r.Key == row.Key),
            MorphContentRowViewModel row => _contentRows.FirstOrDefault(r => r.Key == row.Key),
            MorphPackageRowViewModel row => _packageRows.FirstOrDefault(r => string.Equals(r.Record.Path, row.Record.Path, StringComparison.OrdinalIgnoreCase)),
            _ => null,
        };
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void ApplyFilter()
    {
        var terms = _searchText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var r = _report;
        NameRows = r is null ? [] : r.SameName.Select(g => new MorphNameRowViewModel(g)).Where(x => terms.All(x.Matches)).ToList();
        ContentRows = r is null ? [] : r.SameContent.Select(g => new MorphContentRowViewModel(g)).Where(x => terms.All(x.Matches)).ToList();
        PackageRows = r is null ? [] : r.Packages.Select((p, i) => new MorphPackageRowViewModel(i + 1, p)).Where(x => terms.All(x.Matches)).ToList();
        if (_selected is not null && !NameRows.Contains(_selected) && !ContentRows.Contains(_selected) && !PackageRows.Contains(_selected))
            SelectedItem = null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private async Task SendAsync(IReadOnlyList<IndexRecord> records)
    {
        if (_stageDebloat is null || records.Count == 0 || _isStaging)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Notice = await _stageDebloat(records);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    private void Open(IndexRecord record)
    {
        Navigate(LibrarySectionViewModel.SectionKey);
        _openInLibrary(record);
    }

    internal static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    internal static string PackageName(IndexRecord record) => record.FullName ?? System.IO.Path.GetFileName(record.Path);
}

/// <summary>One name VaM lists more than once.</summary>
public sealed class MorphNameRowViewModel
{
    public MorphNameRowViewModel(SameNameGroup group)
    {
        Group = group;
    }

    public SameNameGroup Group { get; }

    public string Key => Group.Figure + "|" + Group.DisplayName.ToLowerInvariant();

    public string Name => Group.DisplayName;

    public string Figure => string.IsNullOrEmpty(Group.Figure) ? "" : Group.Figure.Replace('_', ' ');

    public int Copies => Group.Copies.Count;

    public int Packages => Group.Packages;

    /// <summary>"Byte-identical" or "2 different contents".</summary>
    public string Content => Group.AllIdentical ? "Byte-identical" : $"{Group.Variants:N0} different contents";

    public bool IsIdentical => Group.AllIdentical;

    public string Original => DuplicateMorphsSectionViewModel.PackageName(Group.Copies[0].Package);

    public int Preloaded => Group.Copies.Count(c => c.Preload);

    public string Title => Figure.Length == 0 ? Name : $"{Name} ({Figure})";

    public string Subtitle => $"{DuplicateMorphsSectionViewModel.Plural(Copies, "copy", "copies")} in {DuplicateMorphsSectionViewModel.Plural(Packages, "package", "packages")} · {Content}";

    public bool Matches(string term) =>
        Name.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Group.Copies.Any(c => DuplicateMorphsSectionViewModel.PackageName(c.Package).Contains(term, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One shape listed under more than one name.</summary>
public sealed class MorphContentRowViewModel
{
    public MorphContentRowViewModel(SameContentGroup group)
    {
        Group = group;
    }

    public SameContentGroup Group { get; }

    public string Key => Group.ContentHash;

    public string Names => string.Join(", ", Group.Names);

    public int Copies => Group.Copies.Count;

    public int Packages => Group.Copies.Select(c => c.Package.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    public string Original => DuplicateMorphsSectionViewModel.PackageName(Group.Copies[0].Package);

    public string Subtitle => $"The same shape file under {DuplicateMorphsSectionViewModel.Plural(Group.Names.Count, "name", "names")} · {DuplicateMorphsSectionViewModel.Plural(Copies, "copy", "copies")} in {DuplicateMorphsSectionViewModel.Plural(Packages, "package", "packages")}";

    public bool Matches(string term) =>
        Names.Contains(term, StringComparison.OrdinalIgnoreCase)
        || Group.Copies.Any(c => DuplicateMorphsSectionViewModel.PackageName(c.Package).Contains(term, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One installed package with morphs, ranked by what it loads at startup.</summary>
public sealed class MorphPackageRowViewModel
{
    public MorphPackageRowViewModel(int rank, MorphPackage package)
    {
        Rank = rank;
        Package = package;
    }

    public int Rank { get; }

    public MorphPackage Package { get; }

    public IndexRecord Record => Package.Package;

    public string Name => DuplicateMorphsSectionViewModel.PackageName(Record);

    /// <summary>"On", "Off" or "Not set".</summary>
    public string PreloadText => Package.Info.PreloadMorphs switch
    {
        true => "On",
        false => "Off",
        null => "Not set",
    };

    public bool Preload => Package.Preload;

    public int Morphs => Package.Morphs;

    public int StartupMorphs => Package.StartupMorphs;

    public long MorphBytes => Package.MorphBytes;

    public string MorphSize => Formatting.Bytes(Package.MorphBytes);

    public int DuplicateNames => Package.DuplicateNames;

    public int IdenticalCopies => Package.IdenticalCopies;

    public bool Matches(string term) => Name.Contains(term, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The detail pane for a group of copies: each copy with its package, path and whether it is the original.</summary>
public sealed class MorphGroupDetailViewModel
{
    /// <param name="candidates">The packages Send to de-bloat would stage for this group; null hides it.</param>
    public MorphGroupDetailViewModel(
        string title,
        string subtitle,
        IReadOnlyList<MorphCopy> copies,
        Action<IndexRecord> open,
        Func<IReadOnlyList<IndexRecord>>? candidates,
        Action<IReadOnlyList<IndexRecord>>? send,
        Func<bool>? canStage)
    {
        Title = title;
        Subtitle = subtitle;
        var variants = copies.Select(c => c.Variant).Distinct().Count();
        Copies = copies.Select(c => new MorphCopyViewModel(c, variants, open)).ToList();
        Candidates = candidates?.Invoke() ?? [];
        HasDebloat = candidates is not null && send is not null;
        SendCommand = new RelayCommand(() => send?.Invoke(Candidates), () => send is not null && Candidates.Count > 0 && (canStage?.Invoke() ?? true));
    }

    private MorphGroupDetailViewModel(string title, string subtitle, IReadOnlyList<MorphCopyViewModel> copies)
    {
        Title = title;
        Subtitle = subtitle;
        Copies = copies;
        Candidates = [];
        SendCommand = new RelayCommand(() => { }, () => false);
    }

    /// <summary>
    /// A same-shape group: labels come from this group, not from the by-name grouping. Its first copy
    /// (the original rule) is the original; every other copy has the identical shape file.
    /// </summary>
    public static MorphGroupDetailViewModel SameShape(string title, string subtitle, IReadOnlyList<MorphCopy> copies, Action<IndexRecord> open) =>
        new(title, subtitle, copies.Select((c, i) => new MorphCopyViewModel(c, i == 0 ? "Original" : "Identical copy", i == 0, open)).ToList());

    public string Title { get; }

    public string Subtitle { get; }

    public IReadOnlyList<MorphCopyViewModel> Copies { get; }

    public string OriginalRule => DuplicateMorphFinder.OriginalRule;

    public IReadOnlyList<IndexRecord> Candidates { get; }

    public bool HasDebloat { get; }

    public ICommand SendCommand { get; }

    public string SendText => Candidates.Count == 1
        ? "Send the identical copy to de-bloat"
        : $"Send identical copies in {Candidates.Count:N0} packages to de-bloat";

    /// <summary>What Send to de-bloat does, or why it can't here.</summary>
    public string SendNote => Candidates.Count > 0
        ? "De-bloat removes every bundled item of those packages that has an identical original installed, not only this morph, and makes them depend on the original instead. Each original is archived first. Nothing changes until you apply it on the Pending screen."
        : "No copy here can be sent: none is byte-identical to its original in another package, or each package holding one is itself an original or is used by other packages.";
}

/// <summary>One copy of a morph in the detail pane.</summary>
public sealed class MorphCopyViewModel
{
    public MorphCopyViewModel(MorphCopy copy, int variants, Action<IndexRecord> open)
    {
        Copy = copy;
        Status = copy.IsOriginal
            ? variants > 1 ? $"Original of content {copy.Variant}" : "Original"
            : copy.IsIdenticalCopy ? "Identical copy" + (variants > 1 ? $" of content {copy.Variant}" : "")
            : copy.FullHash is null ? "Not compared (couldn't be read)"
            : variants > 1 ? $"Same as content {copy.Variant} (another version of the original's package)" : "Same as the original (another version of its package)";
        IsOriginal = copy.IsOriginal;
        OpenCommand = new RelayCommand(() => open(copy.Package));
    }

    /// <summary>A copy whose label the caller worked out for its own group (a same-shape group).</summary>
    public MorphCopyViewModel(MorphCopy copy, string status, bool isOriginal, Action<IndexRecord> open)
    {
        Copy = copy;
        Status = status;
        IsOriginal = isOriginal;
        OpenCommand = new RelayCommand(() => open(copy.Package));
    }

    public MorphCopy Copy { get; }

    public string Package => DuplicateMorphsSectionViewModel.PackageName(Copy.Package);

    public string Path => Copy.Path;

    public string Name => Copy.DisplayName;

    public string Status { get; }

    public bool IsOriginal { get; }

    public bool Preload => Copy.Preload;

    public string Size => Formatting.Bytes(Copy.Morph.Size);

    public ICommand OpenCommand { get; }
}

/// <summary>The detail pane for a package on the startup list.</summary>
public sealed class MorphPackageDetailViewModel
{
    public MorphPackageDetailViewModel(MorphPackageRowViewModel row, Action<IndexRecord> open)
    {
        Row = row;
        OpenCommand = new RelayCommand(() => open(row.Record));
        Morphs = row.Package.Info.Morphs.Select(m => m.DisplayName).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public MorphPackageRowViewModel Row { get; }

    public string Title => Row.Name;

    /// <summary>"Preload morphs: on · 120 morphs (4.2 MB) loaded at every startup".</summary>
    public string Subtitle => Row.Package.Info.PreloadMorphs switch
    {
        true => $"Preload morphs: on · {DuplicateMorphsSectionViewModel.Plural(Row.Morphs, "morph", "morphs")} ({Row.MorphSize}) loaded at every startup",
        false => $"Preload morphs: off · {DuplicateMorphsSectionViewModel.Plural(Row.Morphs, "morph", "morphs")} ({Row.MorphSize})",
        null => $"Preload morphs: not set in meta.json · {DuplicateMorphsSectionViewModel.Plural(Row.Morphs, "morph", "morphs")} ({Row.MorphSize})",
    };

    public string DuplicatesText => $"{DuplicateMorphsSectionViewModel.Plural(Row.DuplicateNames, "morph", "morphs")} VaM also lists from another package · {DuplicateMorphsSectionViewModel.Plural(Row.IdenticalCopies, "identical copy", "identical copies")} of an original elsewhere";

    public IReadOnlyList<string> Morphs { get; }

    public ICommand OpenCommand { get; }
}
