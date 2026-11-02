using System.Collections.Concurrent;
using System.Diagnostics;
using VarManager.Core.Packages;
using VarManager.Core.Shared;

namespace VarManager.Core.Index;

/// <summary>The three folders to scan, from the validated settings. A null folder is skipped.</summary>
public sealed record ScanLocations(string? AddonPackages, string? ArchiveRoot, string? Inbox);

public sealed record ScanProgress(int Done, int Total, string? Current);

/// <summary>
/// Outcome of a scan. When cancelled, <see cref="Index"/> is null and the caller keeps the index
/// it had, so a cancelled scan never leaves a half-built index behind.
/// </summary>
public sealed record ScanResult(
    PackageIndex? Index,
    int Files,
    int Parsed,
    int Unreadable,
    TimeSpan Elapsed,
    bool Cancelled);

/// <summary>
/// Walks AddonPackages and the archive recursively and the inbox's top level, and reads every
/// .var with <see cref="VarReader"/>. Runs off the UI thread; reports progress; can be cancelled.
/// No file is changed and nothing is hashed here (hashes are lazy).
/// </summary>
public sealed class LibraryScanner
{
    /// <summary>Folder depth limit, so a symlink loop can't recurse forever.</summary>
    public const int MaxDepth = 32;

    private readonly Func<string, VarReadResult> _read;

    public LibraryScanner(Func<string, VarReadResult>? read = null)
    {
        _read = read ?? VarReader.Read;
    }

    /// <summary>Finds every .var file and the location it belongs to.</summary>
    public static IReadOnlyList<(string Path, PackageLocation Location)> FindFiles(ScanLocations locations)
    {
        var found = new List<(string, PackageLocation)>();
        Add(found, locations.AddonPackages, PackageLocation.AddonPackages, recurse: true);
        Add(found, locations.ArchiveRoot, PackageLocation.Archive, recurse: true);
        Add(found, locations.Inbox, PackageLocation.Inbox, recurse: false);
        return found;
    }

    /// <summary>Reads every .var into a new index. Every file is parsed; D2-3 adds skipping unchanged ones.</summary>
    public ScanResult FullScan(ScanLocations locations, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var files = FindFiles(locations);
        var records = new ConcurrentBag<IndexRecord>();
        var done = 0;
        var lastReport = Stopwatch.StartNew();
        progress?.Report(new ScanProgress(0, files.Count, null));

        try
        {
            Parallel.ForEach(
                files,
                new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
                file =>
                {
                    var record = ReadOne(file.Path, file.Location);
                    if (record is not null)
                        records.Add(record);

                    var n = Interlocked.Increment(ref done);
                    if (progress is not null && (n == files.Count || lastReport.ElapsedMilliseconds >= 100))
                    {
                        lock (lastReport)
                        {
                            if (n == files.Count || lastReport.ElapsedMilliseconds >= 100)
                            {
                                progress.Report(new ScanProgress(n, files.Count, Path.GetFileName(file.Path)));
                                lastReport.Restart();
                            }
                        }
                    }
                });
        }
        catch (OperationCanceledException)
        {
            return new ScanResult(null, files.Count, done, 0, watch.Elapsed, Cancelled: true);
        }

        var index = new PackageIndex(records, DateTimeOffset.Now);
        return new ScanResult(index, files.Count, files.Count, index.Records.Count(r => r.Unreadable), watch.Elapsed, Cancelled: false);
    }

    /// <summary>Reads one file into a record. Null if the file vanished between listing and reading.</summary>
    public IndexRecord? ReadOne(string path, PackageLocation location)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            return null;
        return IndexRecord.From(_read(path), location, info.Length, info.LastWriteTimeUtc);
    }

    private static void Add(List<(string, PackageLocation)> found, string? root, PackageLocation location, bool recurse)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            IgnoreInaccessible = true,
            MatchType = MatchType.Simple,
            MatchCasing = MatchCasing.CaseInsensitive,
            MaxRecursionDepth = MaxDepth,
            AttributesToSkip = FileAttributes.System,
        };
        foreach (var path in Directory.EnumerateFiles(root, "*" + PackageName.Extension, options))
        {
            // The pattern is a hint; check the extension exactly (no .var.vmpart, no .vars).
            if (path.EndsWith(PackageName.Extension, StringComparison.OrdinalIgnoreCase))
                found.Add((Path.GetFullPath(path), location));
        }
    }
}
