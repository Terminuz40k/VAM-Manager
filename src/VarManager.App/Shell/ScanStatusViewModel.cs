using System.Globalization;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Index;

namespace VarManager.App.Shell;

/// <summary>
/// The scan part of the status bar (docs/UI.md, "Status bar"): last scan time and Refresh when
/// idle; files done / total, a progress bar and Cancel while scanning. Scans run on start and
/// when the user presses Refresh or F5, never in the background.
/// </summary>
public sealed class ScanStatusViewModel : ObservableObject
{
    private readonly Func<IProgress<ScanProgress>, CancellationToken, Task<RefreshOutcome>> _refresh;
    private readonly Func<bool> _canScan;
    private readonly Func<DateTimeOffset> _now;
    private readonly RelayCommand _refreshCommand;
    private readonly RelayCommand _cancelCommand;
    private CancellationTokenSource? _cancellation;
    private bool _isScanning;
    private ScanProgress? _progress;
    private DateTimeOffset? _lastScan;
    private string? _lastResult;
    private string? _problem;

    /// <param name="refresh">Runs one refresh; the app passes the library service with the current folders.</param>
    /// <param name="canScan">False while the folder settings are invalid.</param>
    public ScanStatusViewModel(
        Func<IProgress<ScanProgress>, CancellationToken, Task<RefreshOutcome>> refresh,
        Func<bool> canScan,
        DateTimeOffset? lastScan,
        Func<DateTimeOffset>? now = null)
    {
        _refresh = refresh;
        _canScan = canScan;
        _lastScan = lastScan;
        _now = now ?? (() => DateTimeOffset.Now);
        _refreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsScanning && _canScan());
        _cancelCommand = new RelayCommand(Cancel, () => IsScanning);
    }

    public ICommand RefreshCommand => _refreshCommand;

    public ICommand CancelCommand => _cancelCommand;

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(Text));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>0–1 while scanning; null before the file count is known.</summary>
    public double? ProgressFraction => _progress is { Total: > 0 } p ? (double)p.Done / p.Total : null;

    public bool IsProgressIndeterminate => IsScanning && ProgressFraction is null;

    /// <summary>"Scanning 1,234 / 6,214" while scanning, "Scanned today 16:52" when idle.</summary>
    public string Text
    {
        get
        {
            if (IsScanning)
            {
                if (_progress is not { Total: > 0 } p)
                    return "Looking for packages…";
                var verb = p.Phase switch
                {
                    ScanPhase.CheckingArchive => "Checking archive",
                    ScanPhase.OwnContent => "Reading your content",
                    _ => "Scanning",
                };
                return $"{verb} {p.Done.ToString("N0", CultureInfo.CurrentCulture)} / {p.Total.ToString("N0", CultureInfo.CurrentCulture)}";
            }
            if (_problem is not null)
                return _problem;
            if (!_canScan())
                return "Choose your folders in Settings to scan";
            return _lastScan is null ? "Not scanned yet" : "Scanned " + When(_lastScan.Value, _now());
        }
    }

    /// <summary>Counts from the last scan, shown as a tooltip.</summary>
    public string? LastResult
    {
        get => _lastResult;
        private set => SetProperty(ref _lastResult, value);
    }

    /// <summary>Called by the progress reporter; public for tests.</summary>
    public void OnProgress(ScanProgress progress)
    {
        _progress = progress;
        OnPropertyChanged(nameof(ProgressFraction));
        OnPropertyChanged(nameof(IsProgressIndeterminate));
        OnPropertyChanged(nameof(Text));
    }

    /// <summary>Folder settings changed: refresh the idle text and whether Refresh is allowed.</summary>
    public void OnFoldersChanged()
    {
        OnPropertyChanged(nameof(Text));
        RelayCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Runs a refresh unless one is running or the folders aren't set up.</summary>
    public async Task RefreshAsync()
    {
        if (IsScanning || !_canScan())
            return;

        _cancellation = new CancellationTokenSource();
        _progress = null;
        _problem = null;
        IsScanning = true;
        OnProgress(new ScanProgress(0, 0, null));
        try
        {
            var outcome = await _refresh(new Progress<ScanProgress>(OnProgress), _cancellation.Token);
            if (outcome.Cancelled)
            {
                _problem = "Scan cancelled; the previous index is kept";
            }
            else
            {
                _lastScan = outcome.Scan.Index?.ScannedAt ?? _now();
                LastResult = Describe(outcome.Scan);
                _problem = outcome.SaveError
                    ?? (outcome.ArchiveCheckCancelled ? "Archive check cancelled; it continues on the next scan" : null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _problem = $"Scan failed: {ex.Message}";
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            _progress = null;
            IsScanning = false;
            OnProgress(new ScanProgress(0, 0, null));
        }
    }

    public void Cancel() => _cancellation?.Cancel();

    /// <summary>"today 16:52", "yesterday 09:10", or "2026-10-30 14:00".</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToLocalTime();
        var today = now.ToLocalTime().Date;
        var time = local.ToString("t", CultureInfo.CurrentCulture);
        if (local.Date == today)
            return "today " + time;
        if (local.Date == today.AddDays(-1))
            return "yesterday " + time;
        return local.ToString("yyyy-MM-dd ", CultureInfo.CurrentCulture) + time;
    }

    private static string Describe(ScanResult r)
    {
        var parts = new List<string> { $"{r.Files:N0} packages" };
        if (r.Added > 0) parts.Add($"{r.Added:N0} new");
        if (r.Changed > 0) parts.Add($"{r.Changed:N0} changed");
        if (r.Removed > 0) parts.Add($"{r.Removed:N0} removed");
        if (r.Unreadable > 0) parts.Add($"{r.Unreadable:N0} unreadable");
        parts.Add($"{r.Elapsed.TotalSeconds:N1} s");
        return string.Join(" · ", parts);
    }
}
