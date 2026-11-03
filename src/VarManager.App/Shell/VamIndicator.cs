using System.Windows.Threading;
using VarManager.Core.Files;

namespace VarManager.App.Shell;

/// <summary>
/// Checks every few seconds whether VaM.exe is running and updates the status bar. A process
/// check off the UI thread, not file watching (CLAUDE.md hard rule 6).
/// </summary>
public sealed class VamIndicator : IDisposable
{
    /// <summary>Well inside the 5 seconds the backlog allows (D2-6).</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    private readonly IVamProcessDetector _detector;
    private readonly LibraryStatusViewModel _status;
    private readonly DispatcherTimer _timer;
    private bool _checking;

    public VamIndicator(IVamProcessDetector detector, LibraryStatusViewModel status)
    {
        _detector = detector;
        _status = status;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
        _timer.Tick += async (_, _) => await CheckAsync();
    }

    public void Start()
    {
        _ = CheckAsync();
        _timer.Start();
    }

    /// <summary>One check; call on the UI thread. A check still running is not doubled up.</summary>
    public async Task CheckAsync()
    {
        if (_checking)
            return;
        _checking = true;
        try
        {
            _status.IsVamRunning = await Task.Run(_detector.IsVamRunning);
        }
        catch (InvalidOperationException)
        {
            // The process list can fail transiently; keep the last known state until the next tick.
        }
        finally
        {
            _checking = false;
        }
    }

    public void Dispose() => _timer.Stop();
}
