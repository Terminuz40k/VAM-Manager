using System.Security.Cryptography;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Jobs;

/// <summary>One file a job produced.</summary>
/// <param name="Written">False when an identical file was already there and was left alone.</param>
public sealed record JobOutputFile(string Path, bool Written);

/// <summary>
/// The texture output rules (CLAUDE.md texture rules 1 and 2, SPEC section 3), in one place:
/// never write into an input's folder, never into or as a .var, always under a content-hash name,
/// and never over a different file.
/// </summary>
public static class OutputRules
{
    /// <summary>Hex digits of SHA-256 in an output name: enough to tell versions of one map apart.</summary>
    public const int HashLength = 6;

    /// <summary>
    /// Refuses an output folder that is, or is inside, one of <paramref name="protectedFolders"/>
    /// (input folders), that is inside a .var, or that is a file.
    /// </summary>
    public static void CheckFolder(string outputFolder, IEnumerable<string> protectedFolders)
    {
        if (string.IsNullOrWhiteSpace(outputFolder))
            throw new JobException("The job has no output folder.");
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputFolder));
        if (output.Split(Path.DirectorySeparatorChar).Any(IsVarName))
            throw new JobRefusedException($"Won't write into a .var (texture rule 1): \"{outputFolder}\". Choose an output folder outside the package.");
        if (File.Exists(output))
            throw new JobRefusedException($"The output \"{outputFolder}\" is a file, not a folder.");
        foreach (var folder in protectedFolders)
        {
            if (OutputGuard.IsInside(output, folder))
                throw new JobRefusedException($"Won't write into an input's folder (texture rule 1): \"{outputFolder}\" is in \"{folder}\". Choose another output folder.");
        }
    }

    /// <summary><c>torso_D</c> + bytes → <c>torso_D_3fa91c.png</c>: the first <see cref="HashLength"/> hex digits of the bytes' SHA-256.</summary>
    public static string HashedName(string name, string extension, ReadOnlySpan<byte> bytes)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes))[..HashLength];
        return $"{name}_{hash}{extension}";
    }

    private static bool IsVarName(string segment) => segment.EndsWith(".var", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Writes a job's outputs into its (already checked) output folder. Every file gets a content-hash
/// name; a file that's already there with the same bytes is skipped, one with different bytes is
/// refused. Handlers write only through this class.
/// </summary>
public sealed class JobOutputWriter
{
    private readonly RunState _run;

    internal JobOutputWriter(string folder, IProgress<JobProgress>? progress = null, CancellationToken cancellation = default)
        : this(folder, new RunState(progress, cancellation))
    {
    }

    private JobOutputWriter(string folder, RunState run)
    {
        Folder = Path.GetFullPath(folder);
        _run = run;
    }

    /// <summary>What a writer and its subfolder writers share during one run.</summary>
    private sealed class RunState(IProgress<JobProgress>? progress, CancellationToken cancellation)
    {
        public List<JobOutputFile> Files { get; } = [];

        /// <summary>Folders this run created, in the order it created them.</summary>
        public List<string> CreatedFolders { get; } = [];

        public IProgress<JobProgress>? Progress { get; } = progress;

        public CancellationToken Cancellation { get; } = cancellation;
    }

    /// <summary>
    /// A writer for a subfolder of this one (T8-2: a look's files mirror VaM's folder tree), with the
    /// same rules. Its files count as this writer's files too. <paramref name="relativeFolder"/> is
    /// '/'-separated and must stay inside <see cref="Folder"/>.
    /// </summary>
    public JobOutputWriter In(string relativeFolder)
    {
        if (string.IsNullOrWhiteSpace(relativeFolder) || Path.IsPathRooted(relativeFolder))
            throw new JobException($"\"{relativeFolder}\" isn't a relative output folder.");
        var segments = relativeFolder.Split('/', '\\');
        if (segments.Any(s => s.Length == 0 || s is "." or ".." || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || s.EndsWith(".var", StringComparison.OrdinalIgnoreCase)))
            throw new JobException($"\"{relativeFolder}\" can't be an output folder.");
        return new JobOutputWriter(Path.Combine([Folder, .. segments]), _run);
    }

    public string Folder { get; }

    /// <summary>Everything written or found identical so far, in order.</summary>
    public IReadOnlyList<JobOutputFile> Files => _run.Files;

    /// <summary>Encodes a lossless PNG (8- or 16-bit) and writes it as <c>&lt;name&gt;_&lt;hash&gt;.png</c>.</summary>
    public JobOutputFile WritePng(string name, PlanarImage image, int bitDepth = 8) =>
        Write(name, ".png", ImageIO.EncodePng(image, bitDepth));

    /// <summary>Writes bytes as <c>&lt;name&gt;_&lt;hash&gt;&lt;extension&gt;</c>.</summary>
    public JobOutputFile Write(string name, string extension, byte[] bytes)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            throw new JobException($"\"{name}\" can't be an output name.");
        if (!extension.StartsWith('.') || extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new JobException($"\"{extension}\" isn't a file extension.");
        if (extension.Equals(".var", StringComparison.OrdinalIgnoreCase))
            throw new JobRefusedException("Won't write a .var (texture rule 1).");
        _run.Cancellation.ThrowIfCancellationRequested();

        var path = Path.Combine(Folder, OutputRules.HashedName(name, extension, bytes));
        JobOutputFile result;
        if (File.Exists(path))
        {
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                throw new JobRefusedException($"\"{path}\" exists with different content; won't overwrite it.");
            result = new JobOutputFile(path, Written: false);
        }
        else
        {
            _run.Progress?.Report(new JobProgress($"Writing {Path.GetFileName(path)}"));
            CreateFolder();
            var temp = path + ".tmp";
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: false);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            result = new JobOutputFile(path, Written: true);
        }
        _run.Files.Add(result);
        return result;
    }

    /// <summary>Creates <see cref="Folder"/>, noting each folder that wasn't there, so a run that stops can remove them.</summary>
    private void CreateFolder()
    {
        var missing = new List<string>();
        for (var folder = Folder; !string.IsNullOrEmpty(folder) && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
            missing.Add(folder);
        Directory.CreateDirectory(Folder);
        missing.Reverse();
        foreach (var folder in missing)
        {
            if (!_run.CreatedFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                _run.CreatedFolders.Add(folder);
        }
    }

    /// <summary>
    /// After a run that didn't finish (T9-4): deletes every file this run wrote and every folder it
    /// created that is empty now, deepest first. Files that were there before (identical, not written)
    /// stay. Best effort: a file that can't be deleted is left, and the run's own error still stands.
    /// </summary>
    internal void RemoveWritten()
    {
        foreach (var file in _run.Files.Where(f => f.Written))
        {
            try
            {
                File.Delete(file.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        _run.Files.Clear();
        for (var i = _run.CreatedFolders.Count - 1; i >= 0; i--)
        {
            try
            {
                var folder = _run.CreatedFolders[i];
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        _run.CreatedFolders.Clear();
    }
}
