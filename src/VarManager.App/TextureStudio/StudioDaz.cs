using VarManager.Textures.Daz;

namespace VarManager.App.TextureStudio;

/// <summary>The G2F figure and UV set from a DAZ scan, or why they aren't there.</summary>
/// <param name="Figure">Genesis2Female.dsf, or null.</param>
/// <param name="UvSet">Base Female.dsf (VaM's base female UV layout), or null.</param>
public sealed record G2fFiles(bool Available, string Text, string? Figure, string? UvSet);

/// <summary>What the Texture Studio needs from the DAZ library scan (T2-2) that Settings runs.</summary>
public static class StudioDaz
{
    /// <summary>The route the body swap, cleanup and brow jobs read: the G2F figure and its base UV set.</summary>
    public const string G2fRouteId = "g2f";

    public const string FigureFile = "Genesis2Female.dsf";

    public const string BaseUvSetFile = "Base Female.dsf";

    public static G2fFiles G2f(DazLibraryScan? scan)
    {
        if (scan is null)
            return new G2fFiles(false, "Looking for the DAZ files… (Settings > DAZ library)", null, null);
        var route = scan.Route(G2fRouteId);
        if (route is null)
            return new G2fFiles(false, "The DAZ requirements list has no G2F route.", null, null);
        var figure = route.Files.FirstOrDefault(f => IsFile(f.File.Path, FigureFile))?.FoundAt;
        var uvSet = route.Files.FirstOrDefault(f => IsFile(f.File.Path, BaseUvSetFile))?.FoundAt;
        return route.Available && figure is not null && uvSet is not null
            ? new G2fFiles(true, "Available: the G2F figure and its Base Female UV set were found.", figure, uvSet)
            : new G2fFiles(false, $"Not available: {route.Describe()}. Drop the files into the DAZ files folder or set the DAZ library in Settings.", figure, uvSet);
    }

    /// <summary>True when the path's file name is exactly <paramref name="fileName"/> (case ignored), so "Old Base Female.dsf" doesn't count.</summary>
    internal static bool IsFile(string path, string fileName) =>
        string.Equals(StudioSourceRow.FileName(path), fileName, StringComparison.OrdinalIgnoreCase);
}
