using System.Collections.Concurrent;
using VarManager.Core.Files;

namespace VarManager.Core.Index;

/// <summary>What a refresh did, as the status bar reports it.</summary>
/// <param name="Hashed">Files hashed to check archive copies.</param>
/// <param name="ArchiveCheckCancelled">Cancelled while hashing: the scan is kept, the rest is hashed next time.</param>
public sealed record RefreshOutcome(ScanResult Scan, string? SaveError, int Hashed = 0, bool ArchiveCheckCancelled = false)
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
    /// <summary>Files hashed at the same time while checking the archive; hashing is disk-bound.</summary>
    public const int HashParallelism = 2;

    private readonly IndexStore _store;
    private readonly LibraryScanner _scanner;
    private readonly Func<string, string> _hash;
    private int _refreshing;

    /// <param name="hash">Computes a file's SHA-256; tests count calls through it.</param>
    public LibraryService(IndexStore store, LibraryScanner? scanner = null, Func<string, string>? hash = null)
    {
        _store = store;
        _scanner = scanner ?? new LibraryScanner();
        _hash = hash ?? FileHash.Sha256;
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

        NeedsFullRescan = false;
        var saveError = Publish(result.Index);

        // Then settle archive status (D4-1): hash installed packages that have a same-size archive
        // copy, and those copies. The scan is already shown; hashes found so far are kept on cancel.
        var needed = ArchiveStatusResolver.HashesNeeded(result.Index);
        if (needed.Count == 0)
            return new RefreshOutcome(result, saveError);

        var hashes = HashAll(needed, progress, cancellationToken, out var cancelled);
        if (hashes.Count > 0)
        {
            var updated = new PackageIndex(result.Index.Records, result.Index.ScannedAt);
            foreach (var record in hashes)
                updated.Upsert(record);
            saveError = Publish(updated) ?? saveError;
        }
        return new RefreshOutcome(result, saveError, hashes.Count, cancelled);
    }

    /// <summary>Hashes the files, skipping any that changed since the scan or can't be read.</summary>
    private List<IndexRecord> HashAll(IReadOnlyList<IndexRecord> records, IProgress<ScanProgress>? progress, CancellationToken cancellationToken, out bool cancelled)
    {
        var hashed = new ConcurrentBag<IndexRecord>();
        var done = 0;
        // Counting and reporting together keeps the reports in order, so the last one says all done.
        var gate = new object();
        progress?.Report(new ScanProgress(0, records.Count, null, ScanPhase.CheckingArchive));
        cancelled = false;
        try
        {
            Parallel.ForEach(
                records,
                new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = HashParallelism },
                record =>
                {
                    try
                    {
                        var hash = _hash(record.Path);
                        // A file that changed while it was hashed keeps no hash; the next scan re-reads it.
                        var info = new FileInfo(record.Path);
                        if (info.Exists && info.Length == record.Size && info.LastWriteTimeUtc == record.ModifiedUtc)
                            hashed.Add(record with { Sha256 = hash });
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Locked or gone: its archive status stays unverified until a later scan.
                    }
                    lock (gate)
                        progress?.Report(new ScanProgress(++done, records.Count, Path.GetFileName(record.Path), ScanPhase.CheckingArchive));
                });
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        return hashed.ToList();
    }

    /// <summary>Swaps in the index, saves it and tells listeners; returns the save error, if any.</summary>
    private string? Publish(PackageIndex index)
    {
        Current = index;
        string? saveError = null;
        try
        {
            _store.Save(index);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The index can always be rebuilt from disk; the next start just rescans.
            saveError = $"index.json couldn't be saved: {ex.Message}";
        }
        IndexChanged?.Invoke(this, EventArgs.Empty);
        return saveError;
    }
}
