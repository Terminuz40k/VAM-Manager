using VarManager.Core.Index;
using VarManager.Core.Shared;

namespace VarManager.Core.Strip;

/// <summary>
/// A strip the plugin asked for (P6-2, docs/bridge.md): which of the named dependencies the package
/// lists itself, spelled as its meta.json spells them. Nested ones can't be stripped on their own (D11-2).
/// </summary>
public static class PluginStripRequest
{
    public static IReadOnlyList<string> TopLevel(IndexRecord package, IEnumerable<string> requested)
    {
        var wanted = requested.Select(Canonical).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return package.Dependencies.Where(d => wanted.Contains(Canonical(d))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Canonical(string reference) =>
        PackageReference.TryParse(reference, out var parsed, out _) ? parsed.ToString() : reference.Trim();
}
