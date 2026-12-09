using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using VarManager.Core.Packages;
using VarManager.Core.Security;
using VarManager.Core.Shared;

namespace VarManager.Core.Index;

/// <summary>The three folders to scan, from the validated settings. A null folder is skipped.</summary>
public sealed record ScanLocations(string? AddonPackages, string? ArchiveRoot, string? Inbox, string? Keep = null);

/// <summary>The parts of a refresh: reading packages, hashing to check the archive copies, then reading your own content.</summary>
public enum ScanPhase
{
    Scanning,
    CheckingArchive,
    /// <summary>Reading your own scenes and presets in Saves and Custom (D9-1).</summary>
    OwnContent,
}

public sealed record ScanProgress(int Done, int Total, string? Current, ScanPhase Phase = ScanPhase.Scanning);

/// <summary>A .var found on disk, with the size and mtime the directory listing gave.</summary>
public sealed record FoundFile(string Path, PackageLocation Location, long Size, DateTime ModifiedUtc);

/// <summary>
/// Outcome of a scan or refresh. When cancelled, <see cref="Index"/> is null and the caller keeps
/// the index it had, so a cancelled scan never leaves a half-built index behind.
/// </summary>
public sealed record ScanResult(
    PackageIndex? Index,
    int Files,
    int Parsed,
    int Unreadable,
    TimeSpan Elapsed,
    bool Cancelled,
    int Added = 0,
    int Changed = 0,
    int Removed = 0,
    int Unchanged = 0,
    int SecurityChecked = 0);

/// <summary>
/// Walks AddonPackages, the archive and the Keep folder recursively and the inbox's top level, and reads .var files
/// with <see cref="VarReader"/>. A refresh skips files whose path, size and mtime are unchanged,
/// re-reads changed ones and drops vanished ones. Runs off the UI thread, reports progress, can be
/// cancelled. No file is changed and nothing is hashed here (hashes are lazy).
/// </summary>
public sealed class LibraryScanner
{
    /// <summary>Folder depth limit, so a symlink loop can't recurse forever.</summary>
    public const int MaxDepth = 32;

    private readonly Func<string, VarReadResult> _read;
    private readonly Func<string, SecurityReport> _checkSecurity;

    /// <param name="read">Reads a package; tests count calls through it.</param>
    /// <param name="checkSecurity">The security scan alone (U1-4), for unchanged files that lack it.</param>
    public LibraryScanner(Func<string, VarReadResult>? read = null, Func<string, SecurityReport>? checkSecurity = null)
    {
        _read = read ?? VarReader.Read;
        _checkSecurity = checkSecurity ?? (path => SecurityScanner.ScanFile(path));
    }

    /// <summary>Finds every .var file, its location, size and mtime, in one pass over each folder.</summary>
    public static IReadOnlyList<FoundFile> FindFiles(ScanLocations locations)
    {
        var found = new List<FoundFile>();
        Add(found, locations.AddonPackages, PackageLocation.AddonPackages, recurse: true);
        Add(found, locations.ArchiveRoot, PackageLocation.Archive, recurse: true);
        Add(found, locations.Inbox, PackageLocation.Inbox, recurse: false);
        Add(found, locations.Keep, PackageLocation.Keep, recurse: true);
        return found;
    }

    /// <summary>Reads every .var into a new index (first start, or when index.json was lost).</summary>
    public ScanResult FullScan(ScanLocations locations, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
        Refresh(new PackageIndex(), locations, progress, cancellationToken);

    /// <summary>
    /// Builds an updated index from <paramref name="current"/>: unchanged files (same path, size and
    /// mtime) keep their record, including any hash; new and changed files are read; files that are
    /// gone are dropped. <paramref name="current"/> itself is not modified.
    /// </summary>
    public ScanResult Refresh(PackageIndex current, ScanLocations locations, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var files = FindFiles(locations);
        var records = new ConcurrentBag<IndexRecord>();
        var toRead = new List<(FoundFile File, bool IsNew, string? KnownHash)>();
        // U1-4: unchanged files from before the security scan, or checked with older rules, are only
        // checked for plugin code; everything else in their record stays as it is.
        var toCheck = new List<IndexRecord>();
        var unchanged = 0;

        foreach (var file in files)
        {
            var existing = current.ByPath(file.Path);
            var same = existing is not null && existing.Size == file.Size && existing.ModifiedUtc == file.ModifiedUtc;
            if (same && !existing!.NeedsReread)
            {
                var kept = existing.Location == file.Location ? existing : existing with { Location = file.Location };
                if (kept.NeedsSecurityCheck)
                    toCheck.Add(kept);
                else
                    records.Add(kept);
                unchanged++;
            }
            else
            {
                toRead.Add((file, existing is null, same ? existing!.Sha256 : null));
            }
        }

        var done = unchanged - toCheck.Count;
        var lastReport = Stopwatch.StartNew();
        progress?.Report(new ScanProgress(done, files.Count, null));

        try
        {
            var work = toRead.Select(t => (Read: (FoundFile?)t.File, t.KnownHash, Check: (IndexRecord?)null))
                .Concat(toCheck.Select(r => (Read: (FoundFile?)null, KnownHash: (string?)null, Check: (IndexRecord?)r)));
            Parallel.ForEach(
                work,
                new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
                item =>
                {
                    string path;
                    if (item.Read is { } file)
                    {
                        var record = IndexRecord.From(_read(file.Path), file.Location, file.Size, file.ModifiedUtc, item.KnownHash);
                        // A file the reader couldn't open as a zip (a bad name) still gets its check, once.
                        records.Add(record.NeedsSecurityCheck ? record with { Security = _checkSecurity(file.Path) } : record);
                        path = file.Path;
                    }
                    else
                    {
                        var record = item.Check!;
                        records.Add(record with { Security = _checkSecurity(record.Path) });
                        path = record.Path;
                    }
                    var n = Interlocked.Increment(ref done);
                    if (progress is not null && (n == files.Count || lastReport.ElapsedMilliseconds >= 100))
                    {
                        lock (lastReport)
                        {
                            if (n == files.Count || lastReport.ElapsedMilliseconds >= 100)
                            {
                                progress.Report(new ScanProgress(n, files.Count, Path.GetFileName(path)));
                                lastReport.Restart();
                            }
                        }
                    }
                });
        }
        catch (OperationCanceledException)
        {
            return new ScanResult(null, files.Count, Math.Max(0, done - unchanged), 0, watch.Elapsed, Cancelled: true);
        }

        if (toRead.Count == 0 && toCheck.Count == 0)
            progress?.Report(new ScanProgress(files.Count, files.Count, null));

        var index = new PackageIndex(records, DateTimeOffset.Now);
        var seen = new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        return new ScanResult(
            index,
            files.Count,
            toRead.Count,
            index.Records.Count(r => r.Unreadable),
            watch.Elapsed,
            Cancelled: false,
            Added: toRead.Count(t => t.IsNew),
            Changed: toRead.Count(t => !t.IsNew),
            Removed: current.Records.Count(r => !seen.Contains(r.Path)),
            Unchanged: unchanged,
            SecurityChecked: toCheck.Count);
    }

    private static void Add(List<FoundFile> found, string? root, PackageLocation location, bool recurse)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            IgnoreInaccessible = true,
            MaxRecursionDepth = MaxDepth,
            AttributesToSkip = FileAttributes.System,
        };

        // FileSystemEnumerable hands over size and mtime from the directory listing itself,
        // so an unchanged library needs no extra call per file.
        var enumerable = new FileSystemEnumerable<FoundFile>(
            Path.GetFullPath(root),
            (ref FileSystemEntry e) => new FoundFile(e.ToFullPath(), location, e.Length, e.LastWriteTimeUtc.UtcDateTime),
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
                !e.IsDirectory && e.FileName.EndsWith(PackageName.Extension, StringComparison.OrdinalIgnoreCase),
        };
        found.AddRange(enumerable);
    }
}
