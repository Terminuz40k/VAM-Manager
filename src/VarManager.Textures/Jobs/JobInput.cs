using VarManager.Core.Packages;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Jobs;

/// <summary>
/// One input of a job, resolved: a plain file or one entry of a .var package. Inputs are only ever
/// read (texture rule 1); packages are opened read-only and copied to memory.
/// </summary>
public sealed class JobInput
{
    private JobInput(string source, string name, string? filePath, PackageEntryPath? package, string? varPath, IReadOnlyList<string> folders)
    {
        Source = source;
        Name = name;
        FilePath = filePath;
        Package = package;
        VarPath = varPath;
        ProtectedFolders = folders;
    }

    /// <summary>The input as the job file wrote it.</summary>
    public string Source { get; }

    /// <summary>The file name without its extension (torsoD): the stem handlers name outputs after.</summary>
    public string Name { get; }

    /// <summary>The full path of a plain file input, or null for a package input.</summary>
    public string? FilePath { get; }

    /// <summary>The package path of a package input, or null for a plain file.</summary>
    public PackageEntryPath? Package { get; }

    /// <summary>The .var file a package input was found in.</summary>
    public string? VarPath { get; }

    /// <summary>Folders that outputs must stay out of: the file's folder, the .var's folder, the packages folder.</summary>
    public IReadOnlyList<string> ProtectedFolders { get; }

    public bool IsPackage => Package is not null;

    /// <summary>
    /// Resolves an input as written in a job: relative paths against <paramref name="baseFolder"/>,
    /// references through <paramref name="packagesFolder"/>. Fails if the file, package or entry isn't there.
    /// </summary>
    public static JobInput Resolve(string source, string baseFolder, string? packagesFolder)
    {
        if (string.IsNullOrWhiteSpace(source))
            throw new JobException("An input is empty.");

        if (PackageEntryReader.TryParse(source, out var parsed))
        {
            var package = parsed!;
            var folders = new List<string>();
            string varPath;
            if (package.VarPath is not null)
            {
                varPath = Path.GetFullPath(package.VarPath, baseFolder);
                package = package with { VarPath = varPath };
            }
            else
            {
                if (string.IsNullOrEmpty(packagesFolder))
                    throw new JobException($"\"{source}\" names a package by reference: give a packages folder (job \"packages\", or --packages) to find {package.Reference}.");
                varPath = PackageEntryReader.ResolveVarPath(package, packagesFolder);
                folders.Add(packagesFolder);
            }
            if (!string.IsNullOrEmpty(packagesFolder) && !folders.Contains(packagesFolder))
                folders.Add(packagesFolder); // loose files never belong in AddonPackages
            if (!File.Exists(varPath))
                throw new JobException($"Input \"{source}\": the package \"{varPath}\" doesn't exist.");
            folders.Add(Path.GetDirectoryName(varPath)!);
            return new JobInput(source, Path.GetFileNameWithoutExtension(package.EntryFileName), null, package, varPath, folders);
        }

        var file = Path.GetFullPath(source, baseFolder);
        if (!File.Exists(file))
            throw new JobException($"Input \"{source}\" doesn't exist.");
        return new JobInput(source, Path.GetFileNameWithoutExtension(file), file, null, null, [Path.GetDirectoryName(file)!]);
    }

    /// <summary>The input's bytes. A package entry comes back as a copy in memory.</summary>
    public Stream OpenRead() =>
        Package is not null ? PackageEntryReader.Open(VarPath!, Package.Entry) : File.OpenRead(FilePath!);

    public LoadedImage LoadImage()
    {
        using var stream = OpenRead();
        return ImageIO.Load(stream);
    }
}
