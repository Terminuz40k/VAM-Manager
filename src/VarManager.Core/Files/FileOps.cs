using VarManager.Core.Packages;
namespace VarManager.Core.Files;

/// <summary>
/// The one way Var Manager changes files (CLAUDE.md, "Hard rules"). Every method checks the
/// safety rules first and, with <see cref="FileOpOptions.DryRun"/>, stops there and reports what
/// it would do. Nothing here asks the user; callers stage, review and confirm first (the
/// pending changes queue), and pass the result on to the action log.
/// </summary>
public interface IFileOps
{
    /// <summary>Copies without ever overwriting, and verifies the copy's SHA-256 against the source.</summary>
    FileOpResult Copy(string source, string destination, FileOpOptions options);

    /// <summary>Moves without overwriting. Across drives: verified copy, then the source is removed.</summary>
    FileOpResult Move(string source, string destination, FileOpOptions options);

    /// <summary>
    /// Removes a file. With <paramref name="verifiedArchiveCopy"/> and an identical SHA-256 it is
    /// deleted for good; otherwise it goes to the Recycle Bin (hard rules 2 and 3).
    /// </summary>
    /// <param name="derivation">
    /// Set when the file is Var Manager's own change of the archive copy (a stripped package): then the
    /// archive copy must have the logged original's SHA-256 and the file the logged changed one.
    /// </param>
    FileOpResult Delete(string path, string? verifiedArchiveCopy, FileOpOptions options, RepackDerivation? derivation = null);

    /// <summary>
    /// Replaces a file's contents atomically: <paramref name="write"/> fills a temp file next to it,
    /// <paramref name="verify"/> checks it (returns an error or null), then it replaces the original.
    /// On any failure the original is left untouched (hard rule 7).
    /// </summary>
    FileOpResult Replace(string path, Action<string> write, Func<string, string?>? verify, FileOpOptions options);

    /// <summary>
    /// Writes the entry <paramref name="entry"/> of the package <paramref name="package"/> to a new file
    /// at <paramref name="destination"/> (R1-6). Never overwrites, never writes into the archive, and
    /// verifies the written file's SHA-256 against the entry. The package is only read.
    /// </summary>
    FileOpResult Extract(string package, string entry, string destination, FileOpOptions options);
}

/// <summary>The protected locations, from settings.</summary>
public sealed record FileOpsLocations(string? AddonPackages, string? ArchiveRoot);

public sealed class FileOps : IFileOps
{
    public const string PartialSuffix = ".vmpart";

    private readonly Func<FileOpsLocations> _locations;
    private readonly IVamProcessDetector _vam;
    private readonly IRecycleBin _recycleBin;

    /// <param name="locations">Read on every call, so a settings change applies straight away.</param>
    public FileOps(Func<FileOpsLocations> locations, IVamProcessDetector vam, IRecycleBin recycleBin)
    {
        _locations = locations;
        _vam = vam;
        _recycleBin = recycleBin;
    }

    public FileOpResult Copy(string source, string destination, FileOpOptions options)
    {
        var src = Path.GetFullPath(source);
        var dst = Path.GetFullPath(destination);
        var r = new FileOpResult(FileOpKind.Copy, src, dst, FileOpOutcome.Failed, DryRun: options.DryRun);

        if (!File.Exists(src))
            return r with { Message = "The source file doesn't exist." };
        if (File.Exists(dst))
            return r with { Message = "The destination already exists. Files are never overwritten." };
        if (BlockedByVam(options, src, dst) is { } vamBlock)
            return r with { Outcome = FileOpOutcome.Blocked, Message = vamBlock };

        var size = new FileInfo(src).Length;
        if (options.DryRun)
            return r with { Outcome = FileOpOutcome.WouldRun, Size = size };

        try
        {
            var hash = CopyVerified(src, dst);
            return r with { Outcome = FileOpOutcome.Done, Sha256 = hash, Size = size };
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return r with { Message = ex.Message, Size = size };
        }
    }

    public FileOpResult Move(string source, string destination, FileOpOptions options)
    {
        var src = Path.GetFullPath(source);
        var dst = Path.GetFullPath(destination);
        var r = new FileOpResult(FileOpKind.Move, src, dst, FileOpOutcome.Failed, DryRun: options.DryRun);

        if (!File.Exists(src))
            return r with { Message = "The source file doesn't exist." };
        if (File.Exists(dst))
            return r with { Message = "The destination already exists. Files are never overwritten." };
        if (IsInArchive(src) && !IsArchiveSort(src, dst))
            return r with { Outcome = FileOpOutcome.Blocked, Message = "Files in the archive are never moved or removed." };
        if (BlockedByVam(options, src, dst) is { } vamBlock)
            return r with { Outcome = FileOpOutcome.Blocked, Message = vamBlock };

        var size = new FileInfo(src).Length;
        if (options.DryRun)
            return r with { Outcome = FileOpOutcome.WouldRun, Size = size };

        try
        {
            string hash;
            if (PathRules.SameVolume(src, dst))
            {
                hash = FileHash.Sha256(src);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Move(src, dst, overwrite: false);
            }
            else
            {
                hash = CopyVerified(src, dst);
                File.Delete(src); // safe: an identical, verified copy now exists at dst
            }
            return r with { Outcome = FileOpOutcome.Done, Sha256 = hash, Size = size };
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return r with { Message = ex.Message, Size = size };
        }
    }

    public FileOpResult Delete(string path, string? verifiedArchiveCopy, FileOpOptions options, RepackDerivation? derivation = null)
    {
        var target = Path.GetFullPath(path);
        var permanent = verifiedArchiveCopy is not null;
        var kind = permanent ? FileOpKind.Delete : FileOpKind.Recycle;
        var r = new FileOpResult(kind, target, verifiedArchiveCopy is null ? null : Path.GetFullPath(verifiedArchiveCopy), FileOpOutcome.Failed, DryRun: options.DryRun);

        if (!File.Exists(target))
            return r with { Message = "The file doesn't exist." };
        if (IsInArchive(target))
            return r with { Outcome = FileOpOutcome.Blocked, Message = "Files in the archive are never deleted." };
        if (BlockedByVam(options, target) is { } vamBlock)
            return r with { Outcome = FileOpOutcome.Blocked, Message = vamBlock };

        var size = new FileInfo(target).Length;
        try
        {
            var hash = FileHash.Sha256(target);
            r = r with { Sha256 = hash, Size = size };

            if (permanent)
            {
                var copy = Path.GetFullPath(verifiedArchiveCopy!);
                if (string.Equals(copy, target, StringComparison.OrdinalIgnoreCase))
                    return r with { Message = "A file can't be its own archive copy." };
                if (!IsInArchive(copy))
                    return r with { Message = "The copy isn't in the archive, so the file isn't deleted." };
                if (!File.Exists(copy))
                    return r with { Message = "The archive copy doesn't exist, so the file isn't deleted." };
                if (derivation is not null)
                {
                    // Hard rule 2, exception: a file Var Manager changed (stripped) goes against its original.
                    if (!string.Equals(FileHash.Sha256(copy), derivation.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                        return r with { Message = "The archive copy isn't the logged original, so the file isn't deleted." };
                    if (!string.Equals(hash, derivation.ChangedSha256, StringComparison.OrdinalIgnoreCase))
                        return r with { Message = "The file changed since Var Manager changed it, so it isn't deleted." };
                }
                else if (!string.Equals(FileHash.Sha256(copy), hash, StringComparison.Ordinal))
                {
                    return r with { Message = "The archive copy differs (SHA-256 mismatch), so the file isn't deleted." };
                }
            }

            if (options.DryRun)
                return r with { Outcome = FileOpOutcome.WouldRun };

            if (permanent)
                File.Delete(target);
            else
                _recycleBin.Send(target);
            return r with { Outcome = FileOpOutcome.Done };
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return r with { Message = ex.Message };
        }
    }

    public FileOpResult Replace(string path, Action<string> write, Func<string, string?>? verify, FileOpOptions options)
    {
        var target = Path.GetFullPath(path);
        var r = new FileOpResult(FileOpKind.Replace, target, target, FileOpOutcome.Failed, DryRun: options.DryRun);

        if (!File.Exists(target))
            return r with { Message = "The file to replace doesn't exist." };
        if (IsInArchive(target))
            return r with { Outcome = FileOpOutcome.Blocked, Message = "Files in the archive are never modified." };
        if (BlockedByVam(options, target) is { } vamBlock)
            return r with { Outcome = FileOpOutcome.Blocked, Message = vamBlock };
        if (options.DryRun)
            return r with { Outcome = FileOpOutcome.WouldRun, Size = new FileInfo(target).Length };

        var temp = $"{target}.{Guid.NewGuid():N}{PartialSuffix}";
        try
        {
            write(temp);
            if (!File.Exists(temp))
                return r with { Message = "Nothing was written, so the file wasn't replaced." };

            var problem = verify?.Invoke(temp);
            if (problem is not null)
                return r with { Message = $"The new file didn't pass verification, so the original was kept: {problem}" };

            var hash = FileHash.Sha256(temp);
            var size = new FileInfo(temp).Length;
            File.Replace(temp, target, destinationBackupFileName: null, ignoreMetadataErrors: true);
            return r with { Outcome = FileOpOutcome.Done, Sha256 = hash, Size = size };
        }
        catch (Exception ex) when (IsFileError(ex) || ex is InvalidDataException)
        {
            return r with { Message = $"The original was kept: {ex.Message}" };
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>Copies through a partial file, verifies SHA-256, then gives it its final name. Returns the hash.</summary>
    public FileOpResult Extract(string package, string entry, string destination, FileOpOptions options)
    {
        var src = Path.GetFullPath(package);
        var dst = Path.GetFullPath(destination);
        var r = new FileOpResult(FileOpKind.Extract, src + ":/" + entry, dst, FileOpOutcome.Failed, DryRun: options.DryRun);

        if (!File.Exists(src))
            return r with { Message = "The package doesn't exist." };
        if (File.Exists(dst))
            return r with { Message = "The destination already exists. Files are never overwritten." };
        if (IsInArchive(dst))
            return r with { Outcome = FileOpOutcome.Blocked, Message = "Nothing is written into the archive except whole packages." };
        if (BlockedByVam(options, dst) is { } vamBlock)
            return r with { Outcome = FileOpOutcome.Blocked, Message = vamBlock };

        var partial = dst + PartialSuffix;
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(src);
            var found = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), entry, StringComparison.OrdinalIgnoreCase));
            if (found is null)
                return r with { Message = "The package has no such file." };
            if (options.DryRun)
                return r with { Outcome = FileOpOutcome.WouldRun, Size = found.Length };

            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            string hash;
            using (var input = found.Open())
            using (var output = File.Create(partial))
            using (var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }
                hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            if (!string.Equals(FileHash.Sha256(partial), hash, StringComparison.Ordinal))
                throw new IOException("The written file doesn't match the package's (SHA-256 mismatch); it was removed.");
            File.Move(partial, dst, overwrite: false);
            return r with { Outcome = FileOpOutcome.Done, Sha256 = hash, Size = found.Length };
        }
        catch (Exception ex) when (IsFileError(ex) || ex is InvalidDataException)
        {
            return r with { Message = ex.Message };
        }
        finally
        {
            TryDelete(partial);
        }
    }

    private static string CopyVerified(string src, string dst)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        var partial = dst + PartialSuffix;
        try
        {
            var sourceHash = FileHash.Sha256(src);
            File.Copy(src, partial, overwrite: true);
            File.SetLastWriteTimeUtc(partial, File.GetLastWriteTimeUtc(src));
            var copyHash = FileHash.Sha256(partial);
            if (!string.Equals(sourceHash, copyHash, StringComparison.Ordinal))
                throw new IOException("The copy doesn't match the source (SHA-256 mismatch); it was removed.");

            File.Move(partial, dst, overwrite: false);
            return sourceHash;
        }
        finally
        {
            TryDelete(partial);
        }
    }

    private bool IsInArchive(string path)
    {
        var archive = _locations().ArchiveRoot;
        return !string.IsNullOrEmpty(archive) && PathRules.IsSameOrInside(path, archive);
    }

    /// <summary>
    /// Sort into folders (D16-1) inside the archive: a whole .var renamed into another folder of the
    /// same archive, on the same drive, so its bytes never change and it never leaves the archive.
    /// Re-uploads stay in _reuploads, and nothing moves into it.
    /// </summary>
    private bool IsArchiveSort(string src, string dst) =>
        IsInArchive(dst)
        && PathRules.SameVolume(src, dst)
        && string.Equals(Path.GetExtension(src), ".var", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetFileName(src), Path.GetFileName(dst), StringComparison.OrdinalIgnoreCase)
        && !InReuploads(src) && !InReuploads(dst);

    private bool InReuploads(string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(_locations().ArchiveRoot!), path);
        return relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(s => string.Equals(s, Index.IndexRecord.ReuploadsFolder, StringComparison.OrdinalIgnoreCase));
    }

    private string? BlockedByVam(FileOpOptions options, params string[] paths)
    {
        var addon = _locations().AddonPackages;
        if (options.AllowWhileVamRunning || string.IsNullOrEmpty(addon))
            return null;
        if (!paths.Any(p => PathRules.IsSameOrInside(p, addon)))
            return null;
        return _vam.IsVamRunning()
            ? "VaM is running. Close VaM before changing AddonPackages, or override."
            : null;
    }

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            // A leftover temp file is harmless; the scanner ignores non-.var files.
        }
    }
}
