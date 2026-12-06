using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Files;
using VarManager.Core.Logging;

namespace VarManager.App.Sections;

/// <summary>The action log, newest first, filterable by action. Reloaded every time the section opens.</summary>
public sealed class LogSectionViewModel : SectionViewModel
{
    public const string SectionKey = "log";

    private readonly Func<ActionLogReadResult> _read;
    private IReadOnlyList<LogRowViewModel> _all = [];
    private int _unreadable;
    private string? _loadError;
    private LogFilter _selectedFilter;
    private string _summary = "";
    private bool _isLoading;

    public LogSectionViewModel(Func<ActionLogReadResult> read)
        : base(SectionKey, "Log", "")
    {
        _read = read;
        Filters =
        [
            new LogFilter("All actions", null),
            .. Enum.GetValues<FileOpKind>().Select(k => new LogFilter(LogRowViewModel.ActionName(k), k)),
        ];
        _selectedFilter = Filters[0];
        RefreshCommand = new RelayCommand(() => _ = ReloadAsync());
    }

    public IReadOnlyList<LogFilter> Filters { get; }

    public ObservableCollection<LogRowViewModel> Rows { get; } = [];

    public ICommand RefreshCommand { get; }

    public LogFilter SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (SetProperty(ref _selectedFilter, value ?? Filters[0]))
                ApplyFilter();
        }
    }

    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public override void OnActivated() => _ = ReloadAsync();

    /// <summary>Reads the log off the UI thread, then shows it newest first.</summary>
    public async Task ReloadAsync()
    {
        IsLoading = true;
        try
        {
            var result = await Task.Run(_read);
            _all = result.Entries
                .OrderByDescending(e => e.Timestamp)
                .Select(e => new LogRowViewModel(e))
                .ToList();
            _unreadable = result.UnreadableLines;
            _loadError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _loadError = $"The action log couldn't be read: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var kind = SelectedFilter.Kind;
        Rows.Clear();
        foreach (var row in _all)
        {
            if (kind is null || row.Kind == kind)
                Rows.Add(row);
        }

        if (_loadError is not null)
        {
            Summary = _loadError;
            return;
        }

        var summary = _all.Count == 0
            ? "Nothing has been logged yet. File actions are listed here once they run."
            : kind is null
                ? Count(_all.Count, "entry", "entries")
                : $"{Count(Rows.Count, "entry", "entries")} of {_all.Count.ToString("N0", CultureInfo.CurrentCulture)}";
        if (_unreadable > 0)
            summary += $" · {Count(_unreadable, "damaged line", "damaged lines")} skipped (kept in the file)";
        Summary = summary;
    }

    private static string Count(int n, string one, string many) =>
        $"{n.ToString("N0", CultureInfo.CurrentCulture)} {(n == 1 ? one : many)}";
}

public sealed record LogFilter(string Name, FileOpKind? Kind)
{
    public override string ToString() => Name;
}

/// <summary>One action log entry as the table shows it.</summary>
public sealed class LogRowViewModel
{
    public LogRowViewModel(ActionLogEntry entry)
    {
        Entry = entry;
    }

    public ActionLogEntry Entry { get; }

    public FileOpKind Kind => Entry.Action;

    public string Time => Entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    public string Action => ActionName(Entry.Action);

    public string Result => Entry.DryRun ? $"{ResultName(Entry.Result)} (dry-run)" : ResultName(Entry.Result);

    public bool IsProblem => Entry.Result is FileOpOutcome.Blocked or FileOpOutcome.Failed;

    public string Source => Entry.Source;

    public string Destination => Entry.Destination ?? "";

    public string FileName => Path.GetFileName(Entry.Source);

    public string FromFolder => Path.GetDirectoryName(Entry.Source) ?? "";

    /// <summary>The destination folder, or for a verified delete the folder holding the archive copy.</summary>
    public string ToFolder => Entry.Destination is null ? "" : Path.GetDirectoryName(Entry.Destination) ?? "";

    public string Size => Formatting.Bytes(Entry.Size);

    public string Hash => Formatting.ShortHash(Entry.Sha256);

    public string FullHash => Entry.Sha256 ?? "";

    public string Message => Entry.Message ?? "";

    public static string ActionName(FileOpKind kind) => kind switch
    {
        FileOpKind.Copy => "Copy",
        FileOpKind.Move => "Move",
        FileOpKind.Delete => "Delete",
        FileOpKind.Recycle => "Recycle Bin",
        FileOpKind.Replace => "Repack",
        FileOpKind.Extract => "Extract",
        _ => kind.ToString(),
    };

    private static string ResultName(FileOpOutcome outcome) => outcome switch
    {
        FileOpOutcome.Done => "Done",
        FileOpOutcome.WouldRun => "Would run",
        FileOpOutcome.Blocked => "Blocked",
        FileOpOutcome.Failed => "Failed",
        _ => outcome.ToString(),
    };
}
