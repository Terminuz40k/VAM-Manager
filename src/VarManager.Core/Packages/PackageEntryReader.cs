using System.IO.Compression;
using VarManager.Core.Shared;

namespace VarManager.Core.Packages;

/// <summary>
/// A path to one file inside a package, in one of the two forms Phase 2 accepts as input:
/// <c>C:\folder\Creator.Package.12.var:/Custom/…</c> (a .var on disk) or
/// <c>Creator.Package.12:/Custom/…</c> (a VaM reference, found in a packages folder).
/// Exactly one of <see cref="VarPath"/> and <see cref="Reference"/> is set.
/// </summary>
/// <param name="Entry">The entry inside the zip, with '/' separators and no leading '/'.</param>
public sealed record PackageEntryPath(string? VarPath, PackageReference? Reference, string Entry)
{
    /// <summary>The entry's file name, e.g. torsoD.jpg.</summary>
    public string EntryFileName => Entry[(Entry.LastIndexOf('/') + 1)..];

    public override string ToString() =>
        (VarPath ?? Reference!.ToString()) + ":/" + Entry;
}

/// <summary>
/// Reads single files out of .var packages, read-only, for Phase 2 (docs/phase2/SPEC.md section 12).
/// Sits next to <see cref="VarReader"/>: that one summarizes a whole package and never throws, this one
/// opens one entry and throws a clear error when it can't, because a job can't go on without its input.
/// </summary>
public static class PackageEntryReader
{
    private const string VarSuffix = ".var:";

    /// <summary>
    /// Recognizes a package path. Returns false for anything else (a plain file path), so callers can
    /// fall back to reading a file. <c>SELF:/</c> isn't accepted: it only means something inside a package.
    /// </summary>
    public static bool TryParse(string text, out PackageEntryPath? path)
    {
        path = null;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        text = text.Trim();

        // C:\folder\Creator.Package.12.var:/entry
        var varEnd = text.IndexOf(VarSuffix, StringComparison.OrdinalIgnoreCase);
        if (varEnd > 0)
        {
            var varPath = text[..(varEnd + VarSuffix.Length - 1)];
            var entry = NormalizeEntry(text[(varEnd + VarSuffix.Length)..]);
            if (entry.Length == 0)
                return false;
            path = new PackageEntryPath(varPath, null, entry);
            return true;
        }

        // Creator.Package.12:/entry. A drive letter (C:/…) never parses as a reference.
        var colon = text.IndexOf(':');
        if (colon <= 1 || colon + 1 >= text.Length || text[colon + 1] is not ('/' or '\\'))
            return false;
        var head = text[..colon];
        if (head.IndexOfAny(['/', '\\']) >= 0 || !PackageReference.TryParse(head, out var reference, out _))
            return false;
        var rest = NormalizeEntry(text[(colon + 1)..]);
        if (rest.Length == 0)
            return false;
        path = new PackageEntryPath(null, reference, rest);
        return true;
    }

    /// <summary>
    /// The newest .var under <paramref name="folder"/> (searched recursively, like VaM scans
    /// AddonPackages) that satisfies <paramref name="reference"/>, or null. Ties between duplicates of
    /// the same version go to the first path in ordinal order, so the choice is repeatable.
    /// </summary>
    /// <remarks>A plain folder search for now; resolving through the Phase 1 index can replace it later.</remarks>
    public static string? FindPackage(string folder, PackageReference reference)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"The packages folder \"{folder}\" doesn't exist.");
        return Directory.EnumerateFiles(folder, "*.var", SearchOption.AllDirectories)
            .Select(p => (Path: p, Name: PackageName.TryParseFileName(p, out var name, out _) ? name : null))
            .Where(x => x.Name is not null && reference.IsSatisfiedBy(x.Name))
            .OrderByDescending(x => x.Name!.Version)
            .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Path)
            .FirstOrDefault();
    }

    /// <summary>
    /// The .var file a package path points at. A reference is looked up in <paramref name="packagesFolder"/>;
    /// without one it can't be resolved.
    /// </summary>
    public static string ResolveVarPath(PackageEntryPath path, string? packagesFolder)
    {
        if (path.VarPath is not null)
            return path.VarPath;
        if (string.IsNullOrEmpty(packagesFolder))
            throw new ArgumentException($"\"{path}\" names a package, not a file: give a packages folder to look for {path.Reference}.");
        return FindPackage(packagesFolder, path.Reference!)
            ?? throw new FileNotFoundException($"No package matching {path.Reference} under \"{packagesFolder}\".");
    }

    /// <summary>
    /// Copies one entry of a .var into memory and returns it, positioned at the start. The entry name is
    /// matched case-insensitively, with either slash. The package is opened read-only and closed again.
    /// </summary>
    /// <summary>The largest entry read into memory: far above any real texture.</summary>
    public const long MaxEntryBytes = 512L * 1024 * 1024;

    public static MemoryStream Open(string varPath, string entry)
    {
        if (!File.Exists(varPath))
            throw new FileNotFoundException($"The package \"{varPath}\" doesn't exist.", varPath);
        var wanted = NormalizeEntry(entry);
        try
        {
            using var zip = ZipFile.OpenRead(varPath);
            var match = zip.Entries
                .Where(e => string.Equals(NormalizeEntry(e.FullName), wanted, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName, StringComparer.Ordinal)
                .FirstOrDefault()
                ?? throw new FileNotFoundException($"\"{Path.GetFileName(varPath)}\" has no file \"{wanted}\".", varPath);
            if (match.Length > MaxEntryBytes)
                throw new InvalidDataException($"\"{wanted}\" in \"{Path.GetFileName(varPath)}\" claims {match.Length} bytes; entries over {MaxEntryBytes} bytes aren't read.");
            // The header's length is only a hint: cap the up-front allocation.
            var copy = new MemoryStream((int)Math.Clamp(match.Length, 0, 64L * 1024 * 1024));
            using (var source = match.Open())
                source.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"\"{Path.GetFileName(varPath)}\" isn't a readable zip: {ex.Message}", ex);
        }
    }

    /// <summary>Opens a parsed package path; see <see cref="ResolveVarPath"/> and <see cref="Open(string, string)"/>.</summary>
    public static MemoryStream Open(PackageEntryPath path, string? packagesFolder) =>
        Open(ResolveVarPath(path, packagesFolder), path.Entry);

    private static string NormalizeEntry(string entry) => entry.Replace('\\', '/').TrimStart('/');
}
