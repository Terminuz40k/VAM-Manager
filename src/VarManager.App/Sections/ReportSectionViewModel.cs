using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Shared;

namespace VarManager.App.Sections;

/// <summary>
/// The Report section (D10-1): one screen with the numbers from the index, the largest installed
/// packages (each opens in the Library) and the missing dependencies, with Restore from archive
/// staged through D4-3. Worked out off the UI thread when shown, again after a change.
/// </summary>
public sealed class ReportSectionViewModel : SectionViewModel
{
    public const string SectionKey = "report";

    private readonly Func<(PackageIndex Index, Func<IndexRecord, LookVerdict> Look)> _source;
    private readonly Func<IReadOnlyList<IndexRecord>, Task<string>>? _restore;
    private readonly Action<IndexRecord>? _openInLibrary;
    private LibraryReport? _report;
    private bool _stale = true;
    private bool _isStaging;
    private string? _notice;
    private int _loadVersion;

    /// <param name="restore">Stages archive copies into AddonPackages (D4-3) and returns what happened.</param>
    /// <param name="openInLibrary">Shows a package in the Library.</param>
    public ReportSectionViewModel(
        Func<(PackageIndex Index, Func<IndexRecord, LookVerdict> Look)> source,
        Func<IReadOnlyList<IndexRecord>, Task<string>>? restore = null,
        Action<IndexRecord>? openInLibrary = null)
        : base(SectionKey, "Report", "")
    {
        Description = "Counts and sizes for AddonPackages and the archive, missing dependencies and the largest installed packages.";
        _source = source;
        _restore = restore;
        _openInLibrary = openInLibrary;
        RestoreCommand = new RelayCommand(() => _ = RestoreAsync(), () => CanRestore);
        OpenMissingCommand = new RelayCommand(() => Navigate(MissingSectionViewModel.SectionKey));
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
        OpenPendingCommand = new RelayCommand(() => Navigate(PendingSectionViewModel.SectionKey));
    }

    public LibraryReport? Report
    {
        get => _report;
        private set
        {
            if (!SetProperty(ref _report, value))
                return;
            OnPropertyChanged(string.Empty);
        }
    }

    public bool IsLoading => _report is null;

    public string AddonPackagesCount => Count(_report?.Totals.AddonPackages.Count);

    public string AddonPackagesSize => Formatting.Bytes(_report?.Totals.AddonPackages.Size ?? 0);

    public string ArchiveCount => Count(_report?.Totals.Archive.Count);

    public string ArchiveSize => Formatting.Bytes(_report?.Totals.Archive.Size ?? 0);

    /// <summary>"8,903 files · 6,120 packages · 2,340 not installed".</summary>
    public string ArchiveDetail => _report is null ? "" :
        $"{Count(_report.ArchivedPackages)} packages · {Count(_report.ArchiveOnly)} not installed";

    public string InboxText => _report is null ? "" :
        $"Inbox: {Count(_report.Inbox.Count)} files · {Formatting.Bytes(_report.Inbox.Size)}";

    public string LooksText => _report is null ? "" : $"{Count(_report.Looks.Count)} · {Formatting.Bytes(_report.Looks.Size)}";

    public string OtherText => _report is null ? "" : $"{Count(_report.Other.Count)} · {Formatting.Bytes(_report.Other.Size)}";

    /// <summary>Share of AddonPackages space that looks take, 0 to 1, for the bar.</summary>
    public double LooksShare => _report is { } r && r.Looks.Size + r.Other.Size > 0 ? (double)r.Looks.Size / (r.Looks.Size + r.Other.Size) : 0;

    public string UnreadableText => _report is { Unreadable: > 0 } r ? $"{Count(r.Unreadable)} unreadable" : "";

    public IReadOnlyList<ReportPackageViewModel> Largest =>
        _report?.Largest.Select((r, i) => new ReportPackageViewModel(i + 1, r, _openInLibrary is null ? null : OpenInLibrary)).ToList() ?? [];

    private void OpenInLibrary(IndexRecord record)
    {
        Navigate(LibrarySectionViewModel.SectionKey);
        _openInLibrary!(record);
    }

    /// <summary>"37 missing references, needed by 120 packages", or "No missing dependencies".</summary>
    public string MissingText => _report is null ? ""
        : _report.MissingReferences == 0 ? "No missing dependencies"
        : $"{Plural(_report.MissingReferences, "missing reference", "missing references")}, needed by {Plural(_report.PackagesWithMissing, "installed package", "installed packages")}";

    public string RestoreText => $"Restore {Count(_report?.RestorableFromArchive.Count ?? 0)} from archive";

    public bool CanRestore => _restore is not null && !_isStaging && _report is { RestorableFromArchive.Count: > 0 };

    public ICommand RestoreCommand { get; }

    public ICommand OpenMissingCommand { get; }

    public ICommand DismissNoticeCommand { get; }

    public ICommand OpenPendingCommand { get; }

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

    public void Invalidate()
    {
        _stale = true;
        if (IsSelected)
            _ = LoadAsync();
    }

    public override void OnActivated()
    {
        base.OnActivated();
        if (_stale)
            _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        _stale = false;
        var version = ++_loadVersion;
        var (index, look) = _source();
        var report = await Task.Run(() => LibraryReport.From(index, look));
        if (version == _loadVersion)
            Report = report;
    }

    private async Task RestoreAsync()
    {
        if (!CanRestore)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Notice = await _restore!(_report!.RestorableFromArchive);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    private static string Count(int? n) => (n ?? 0).ToString("N0");

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{Count(n)} {many}";
}

/// <summary>One of the largest packages: rank, name, size, and a link to it in the Library.</summary>
public sealed class ReportPackageViewModel
{
    public ReportPackageViewModel(int rank, IndexRecord record, Action<IndexRecord>? open)
    {
        Rank = rank;
        Record = record;
        OpenCommand = open is null ? null : new RelayCommand(() => open(record));
    }

    public int Rank { get; }

    public IndexRecord Record { get; }

    public string Name => Record.FullName ?? System.IO.Path.GetFileName(Record.Path);

    public string SizeText => Formatting.Bytes(Record.Size);

    public ICommand? OpenCommand { get; }
}
