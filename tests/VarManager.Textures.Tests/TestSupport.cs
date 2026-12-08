namespace VarManager.Textures.Tests;

/// <summary>A temporary folder, deleted when disposed.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vmtex-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// A test that needs the user's samples/ folder. It is reported as skipped, not passed, when the
/// samples aren't there (CI, a fresh clone).
/// </summary>
internal sealed class SamplesFactAttribute : FactAttribute
{
    public SamplesFactAttribute()
    {
        if (Samples.Root is null)
            Skip = "samples/ not found (set VM_SAMPLES to point at it).";
    }
}

/// <summary>A theory that needs samples/: skipped, not passed, when they aren't there.</summary>
internal sealed class SamplesTheoryAttribute : TheoryAttribute
{
    public SamplesTheoryAttribute()
    {
        if (Samples.Root is null)
            Skip = "samples/ not found (set VM_SAMPLES to point at it).";
    }
}

/// <summary>
/// The user's real sample files in samples/ (git-ignored, never in CI). Tests that use them are
/// marked [SamplesFact] so they show as skipped when the samples are absent.
/// </summary>
internal static class Samples
{
    /// <summary>
    /// samples/ in the repo root, or the folder in the VM_SAMPLES environment variable (for a
    /// second checkout, such as a git worktree, that has no samples/ of its own).
    /// </summary>
    public static string? Root
    {
        get
        {
            if (Environment.GetEnvironmentVariable("VM_SAMPLES") is { Length: > 0 } configured)
                return Directory.Exists(configured) ? configured : null;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "VarManager.slnx")))
                {
                    var samples = System.IO.Path.Combine(dir.FullName, "samples");
                    return Directory.Exists(samples) ? samples : null;
                }
            }
            return null;
        }
    }

    /// <summary>The first file matching <paramref name="pattern"/> under samples/<paramref name="folder"/>, or null.</summary>
    public static string? Find(string folder, string pattern)
    {
        if (Root is not { } root)
            return null;
        var dir = System.IO.Path.Combine(root, folder);
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, pattern, SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            : null;
    }
}
