using VarManager.Core.Index;
using VarManager.Core.Shared;

namespace VarManager.Core.OwnContent;

/// <summary>
/// Looks the plugin made presets for (P4-4): a .vap in Custom/Atom/Person/Appearance/Creator/Package,
/// the folder <see cref="PresetTransform.Folder"/> names. Found by the own-content scan, so a
/// preset made in VaM shows after the next Refresh.
/// </summary>
public sealed class GeneratedPresets
{
    public static readonly GeneratedPresets None = new(new OwnContentIndex(), null);

    /// <summary>Folder relative to the VaM root ("Custom/Atom/Person/Appearance/Creator/Package") to its presets' full paths.</summary>
    private readonly Dictionary<string, List<string>> _folders = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

    public GeneratedPresets(OwnContentIndex content, string? vamRoot)
    {
        if (string.IsNullOrEmpty(vamRoot))
            return;
        foreach (var file in content.Files)
        {
            if (!file.Path.EndsWith(".vap", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(file.Path) is not { } folder)
                continue;
            var relative = Path.GetRelativePath(vamRoot, folder).Replace('\\', '/');
            if (!relative.StartsWith(PresetTransform.AppearanceRoot + "/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!_folders.TryGetValue(relative, out var files))
                _folders[relative] = files = [];
            files.Add(file.Path);
            _files.Add(file.Path);
        }
        foreach (var files in _folders.Values)
            files.Sort(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True when the package's generated preset folder holds a preset.</summary>
    public bool For(IndexRecord record) => Files(record).Count > 0;

    /// <summary>The presets in the package's generated preset folder, as full paths sorted by name; empty for none.</summary>
    public IReadOnlyList<string> Files(IndexRecord record) =>
        record.Creator is { } creator && record.Package is { } package
        && _folders.TryGetValue(PresetTransform.Folder(PresetTransform.AppearanceRoot, creator, package), out var files)
            ? files : [];

    /// <summary>Same preset files as <paramref name="other"/>: nothing to show again.</summary>
    public bool SameAs(GeneratedPresets other) => _files.SetEquals(other._files);
}
