using VarManager.Core.Packages;
using VarManager.Core.Shared;

namespace VarManager.Core.TextureSets;

/// <summary>
/// The path forms a <c>textures</c> slot can hold (docs/phase2/SPEC.md 12.1), sorted out:
/// <c>SELF:/…</c> (same package), <c>Creator.Package.N:/…</c> (another package), a VaM-relative
/// <c>Custom/…</c> or <c>Saves/…</c> path (loose files under the VaM folder, or built-in content), or a
/// path relative to the preset or scene's own folder (a bare file name).
/// </summary>
public static class TexturePaths
{
    private const string Self = "SELF:/";

    /// <summary>
    /// The entry inside the same package that <paramref name="path"/> names, for a slot written in
    /// <paramref name="source"/> (an entry): <c>SELF:/x</c> gives x, a relative path is taken from the
    /// source's folder. Null for a reference to another package or a VaM-relative path.
    /// </summary>
    public static string? LocalEntry(string path, string source)
    {
        var p = Normalize(path);
        if (p.StartsWith(Self, StringComparison.OrdinalIgnoreCase))
            return Clean(p[Self.Length..]);
        if (IsReference(p) || IsVamRelative(p))
            return null;
        return Relative(source, p);
    }

    /// <summary>A reference to a file in another package: "Creator.Package.latest:/Custom/…".</summary>
    public static bool TryReference(string path, out PackageReference? reference, out string entry)
    {
        reference = null;
        entry = "";
        if (!PackageEntryReader.TryParse(Normalize(path), out var parsed) || parsed?.Reference is null)
            return false;
        reference = parsed.Reference;
        entry = parsed.Entry;
        return true;
    }

    /// <summary>A path relative to the VaM folder: "Custom/Atom/Person/Textures/…" with no package prefix.</summary>
    public static bool IsVamRelative(string path)
    {
        var p = Normalize(path);
        return !p.Contains(':') && (p.StartsWith("Custom/", StringComparison.OrdinalIgnoreCase) || p.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A path relative to the folder of <paramref name="source"/> ('/'-separated), with "." and ".." resolved.</summary>
    public static string Relative(string source, string path)
    {
        var slash = source.Replace('\\', '/').LastIndexOf('/');
        var folder = slash < 0 ? "" : source.Replace('\\', '/')[..(slash + 1)];
        return Clean(folder + Normalize(path));
    }

    private static bool IsReference(string path)
    {
        var colon = path.IndexOf(":/", StringComparison.Ordinal);
        return colon > 1;
    }

    private static string Normalize(string path) => path.Trim().Replace('\\', '/');

    /// <summary>Drops empty, "." and ".." parts.</summary>
    private static string Clean(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part.Length == 0 || part == ".")
                continue;
            if (part == "..")
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return string.Join('/', parts);
    }
}
