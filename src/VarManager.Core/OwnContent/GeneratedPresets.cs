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

    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);

    public GeneratedPresets(OwnContentIndex content, string? vamRoot)
    {
        if (string.IsNullOrEmpty(vamRoot))
            return;
        foreach (var file in content.Files)
        {
            if (!file.Path.EndsWith(".vap", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(file.Path) is not { } folder)
                continue;
            var relative = Path.GetRelativePath(vamRoot, folder).Replace('\\', '/');
            if (relative.StartsWith(PresetTransform.AppearanceRoot + "/", StringComparison.OrdinalIgnoreCase))
                _folders.Add(relative);
        }
    }

    /// <summary>True when the package's generated preset folder holds a preset.</summary>
    public bool For(IndexRecord record) =>
        record.Creator is { } creator && record.Package is { } package
        && _folders.Contains(PresetTransform.Folder(PresetTransform.AppearanceRoot, creator, package));

    /// <summary>Same folders as <paramref name="other"/>: nothing to show again.</summary>
    public bool SameAs(GeneratedPresets other) => _folders.SetEquals(other._folders);
}
