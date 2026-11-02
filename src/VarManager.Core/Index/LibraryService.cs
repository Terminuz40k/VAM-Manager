namespace VarManager.Core.Index;

/// <summary>What a refresh did, as the status bar reports it.</summary>
public sealed record RefreshOutcome(ScanResult Scan, string? SaveError)
{
    public bool Cancelled => Scan.Cancelled;
}

/// <summary>
/// Owns the package index for the app: loads index.json at start, runs refreshes off the UI
/// thread, swaps in the new index and saves it. A cancelled refresh changes nothing, in memory
/// or on disk. Scans run only when asked (start-up and Refresh); there is no file watching.
/// </summary>
public sealed class LibraryService
{
    private readonly IndexStore _store;
    private readonly LibraryScanner _scanner;
    private int _refreshing;

    public LibraryService(IndexStore store, LibraryScanner? scanner = null)
    {
        _store = store;
        _scanner = scanner ?? new LibraryScanner();
        var loaded = store.Load();
        Current = loaded.Index;
        NeedsFullRescan = loaded.NeedsFullRescan;
        LoadError = loaded.Error;
    }

    /// <summary>The index as of the last finished refresh (or as loaded from index.json).</summary>
    public PackageIndex Current { get; private set; }

    /// <summary>True when index.json was missing or unreadable; the next refresh reads everything.</summary>
    public bool NeedsFullRescan { get; private set; }

    public string? LoadError { get; }

    public bool IsRefreshing => Volatile.Read(ref _refreshing) == 1;

    /// <summary>Raised after a refresh has replaced <see cref="Current"/> (on the refreshing thread).</summary>
    public event EventHandler? IndexChanged;

    /// <summary>
    /// Refreshes the index from disk on a background thread. Only one refresh runs at a time;
    /// a second call while one is running throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public async Task<RefreshOutcome> RefreshAsync(ScanLocations locations, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0)
            throw new InvalidOperationException("A refresh is already running.");
        try
        {
            return await Task.Run(() => Refresh(locations, progress, cancellationToken), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _refreshing, 0);
        }
    }

    private RefreshOutcome Refresh(ScanLocations locations, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        var result = _scanner.Refresh(Current, locations, progress, cancellationToken);
        if (result.Cancelled || result.Index is null)
            return new RefreshOutcome(result, null);

        Current = result.Index;
        NeedsFullRescan = false;
        string? saveError = null;
        try
        {
            _store.Save(result.Index);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The index can always be rebuilt from disk; the next start just rescans.
            saveError = $"index.json couldn't be saved: {ex.Message}";
        }
        IndexChanged?.Invoke(this, EventArgs.Empty);
        return new RefreshOutcome(result, saveError);
    }
}
