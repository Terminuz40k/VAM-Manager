using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using VarManager.Core.Files;

namespace VarManager.Core.Packages;

/// <summary>
/// Changes entries inside a .var (D11-1), for stripping dependencies (meta.json) and de-bloating
/// (scene and preset JSON). Hard rule 7: the archive must hold an identical copy of the original
/// first; the new file is written to a temp file next to the original, checked (it opens as a zip,
/// meta.json parses, every entry not changed has exactly the bytes it had), and only then replaces
/// the original atomically through <see cref="IFileOps.Replace"/>. On any failure, a locked file
/// included, the original is left as it was.
/// </summary>
public static class VarRepacker
{
    public const string MetaEntry = "meta.json";

    /// <param name="changes">Entry name to its new contents; null removes the entry. Names match case-insensitively.</param>
    /// <param name="archiveCopy">The archive file that must be identical to <paramref name="varPath"/> now.</param>
    /// <param name="hash">SHA-256 of a file; the app passes one backed by the index's hashes.</param>
    /// <param name="derivation">Set when the package is Var Manager's own earlier change of the archive copy.</param>
    public static FileOpResult Repack(
        IFileOps ops,
        string varPath,
        IReadOnlyDictionary<string, byte[]?> changes,
        string? archiveCopy,
        FileOpOptions options,
        Func<string, string>? hash = null,
        RepackDerivation? derivation = null)
    {
        hash ??= FileHash.Sha256;
        var target = Path.GetFullPath(varPath);
        var refused = new FileOpResult(FileOpKind.Replace, target, target, FileOpOutcome.Blocked, DryRun: options.DryRun);
        if (changes.Count == 0)
            return refused with { Outcome = FileOpOutcome.Failed, Message = "Nothing to change." };
        if ((derivation is null ? OriginalArchived(target, archiveCopy, hash) : DerivedFromArchived(target, archiveCopy, derivation, hash)) is { } problem)
            return refused with { Message = problem };

        var byName = new Dictionary<string, byte[]?>(changes, StringComparer.OrdinalIgnoreCase);
        return ops.Replace(target, temp => Write(target, temp, byName), temp => Verify(target, temp, byName), options);
    }

    /// <summary>
    /// Null when the archive copy is the original (its SHA-256 matches) and the file is still exactly
    /// Var Manager's earlier change of it; otherwise why not.
    /// </summary>
    public static string? DerivedFromArchived(string varPath, string? archiveCopy, RepackDerivation derivation, Func<string, string> hash)
    {
        if (string.IsNullOrEmpty(archiveCopy) || !File.Exists(archiveCopy))
            return "The archive original is missing, so the package isn't changed again.";
        try
        {
            if (!string.Equals(hash(archiveCopy), derivation.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                return "The archive copy isn't the original that was logged, so the package isn't changed again.";
            if (!string.Equals(hash(varPath), derivation.ChangedSha256, StringComparison.OrdinalIgnoreCase))
                return "The file changed since Var Manager last changed it. Restore the original first.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The archive copy couldn't be compared: {ex.Message}";
        }
        return null;
    }

    /// <summary>Null when the archive holds an identical copy of the file; otherwise why not.</summary>
    public static string? OriginalArchived(string varPath, string? archiveCopy, Func<string, string> hash)
    {
        if (string.IsNullOrEmpty(archiveCopy) || !File.Exists(archiveCopy))
            return "Archive the original first: a package is only changed when the archive has an identical copy.";
        try
        {
            if (new FileInfo(archiveCopy).Length != new FileInfo(varPath).Length
                || !string.Equals(hash(archiveCopy), hash(varPath), StringComparison.OrdinalIgnoreCase))
                return "The archive copy isn't identical to this file, so the original isn't safe yet. Archive it first.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The archive copy couldn't be compared: {ex.Message}";
        }
        return null;
    }

    /// <summary>Copies every entry in order, with its name and date, swapping in or leaving out the changed ones.</summary>
    private static void Write(string source, string temp, IReadOnlyDictionary<string, byte[]?> changes)
    {
        using var input = ZipFile.OpenRead(source);
        using var output = ZipFile.Open(temp, ZipArchiveMode.Create);
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in input.Entries)
        {
            if (changes.TryGetValue(entry.FullName, out var replacement))
            {
                done.Add(entry.FullName);
                if (replacement is not null)
                    WriteEntry(output, entry.FullName, entry.LastWriteTime, replacement, CompressionLevel.Optimal);
                continue;
            }
            // Stored entries stay stored, so a reader that expects that (images, audio) sees no change.
            var level = entry.Length > 0 && entry.CompressedLength == entry.Length ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
            var copy = output.CreateEntry(entry.FullName, level);
            copy.LastWriteTime = entry.LastWriteTime;
            using var from = entry.Open();
            using var to = copy.Open();
            from.CopyTo(to);
        }
        foreach (var (name, contents) in changes)
        {
            if (contents is not null && !done.Contains(name))
                WriteEntry(output, name, DateTimeOffset.Now, contents, CompressionLevel.Optimal);
        }
    }

    private static void WriteEntry(ZipArchive zip, string name, DateTimeOffset date, byte[] contents, CompressionLevel level)
    {
        var entry = zip.CreateEntry(name, level);
        entry.LastWriteTime = date;
        using var stream = entry.Open();
        stream.Write(contents);
    }

    /// <summary>The new file opens, has a parsable meta.json, and every entry has the bytes it should have.</summary>
    private static string? Verify(string source, string temp, IReadOnlyDictionary<string, byte[]?> changes)
    {
        using var original = ZipFile.OpenRead(source);
        using var repacked = ZipFile.OpenRead(temp);
        var entries = repacked.Entries.ToDictionary(e => e.FullName, StringComparer.OrdinalIgnoreCase);

        if (!entries.TryGetValue(MetaEntry, out var meta))
            return "meta.json is missing.";
        try
        {
            using var reader = new StreamReader(meta.Open());
            VarReader.ParseMeta(reader.ReadToEnd());
        }
        catch (JsonException ex)
        {
            return $"meta.json doesn't parse: {ex.Message}";
        }

        foreach (var entry in original.Entries)
        {
            if (changes.ContainsKey(entry.FullName))
                continue;
            if (!entries.TryGetValue(entry.FullName, out var copy))
                return $"{entry.FullName} is missing.";
            if (!SameBytes(entry, copy))
                return $"{entry.FullName} isn't byte-identical to the original.";
        }
        foreach (var (name, contents) in changes)
        {
            if (contents is null)
            {
                if (entries.ContainsKey(name))
                    return $"{name} should have been removed.";
                continue;
            }
            if (!entries.TryGetValue(name, out var changed) || !Hash(changed).AsSpan().SequenceEqual(SHA256.HashData(contents)))
                return $"{name} doesn't have the new contents.";
        }
        return null;
    }

    private static bool SameBytes(ZipArchiveEntry a, ZipArchiveEntry b) =>
        a.Length == b.Length && Hash(a).AsSpan().SequenceEqual(Hash(b));

    private static byte[] Hash(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return SHA256.HashData(stream);
    }
}
