using VarManager.Core.Pending;

namespace VarManager.Core.Debloat;

/// <summary>
/// Plans "Extract" (R1-6): copies a morph (its .vmi and .vmb together) or a skin texture out of a
/// package into the VaM folder as loose files, at the same path it has inside the package. A morph
/// at Custom/Atom/Person/Morphs/female_genitalia/K/Labia.vmi lands in
/// &lt;VaM&gt;\Custom\Atom\Person\Morphs\female_genitalia\K\Labia.vmi, where VaM finds it for any
/// character. The package is only read; a file already on disk is never overwritten.
/// </summary>
public static class ExtractPlanner
{
    public const string Action = "Extract";

    /// <summary>Morphs and textures: loose files VaM loads on their own. Hair and clothing aren't offered.</summary>
    public static bool CanExtract(AssetItem item) => item.Kind is AssetKind.Morph or AssetKind.Texture;

    /// <summary>Where an entry of a package goes in the VaM folder.</summary>
    public static string Destination(string vamRoot, string entry) =>
        Path.GetFullPath(Path.Combine(vamRoot, AssetGrouper.Normalize(entry).Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>
    /// Stages one entry with an Extract step per file of <paramref name="item"/>. Returns null on
    /// success, else why nothing was staged: a file is on disk already, the item is queued, or a
    /// path would leave the VaM folder.
    /// </summary>
    public static string? Stage(PendingQueue queue, string package, string packageName, AssetItem item, string vamRoot)
    {
        if (!CanExtract(item))
            return "Only morphs and textures can be extracted.";
        var root = Path.GetFullPath(vamRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var queued = queue.Entries.Where(e => e.Action == Action).SelectMany(e => e.Steps)
            .Select(s => s.Destination).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var steps = new List<PendingStep>();
        foreach (var file in item.Files)
        {
            var destination = Destination(vamRoot, file);
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return $"{file} would land outside the VaM folder.";
            if (queued.Contains(destination))
                return "It's already in the queue.";
            if (File.Exists(destination))
                return $"{Path.GetFileName(destination)} is already in your VaM folder; it's never overwritten.";
            steps.Add(PendingStep.Extract(Path.GetFullPath(package), AssetGrouper.Normalize(file), destination));
        }
        var what = item.Kind == AssetKind.Morph ? $"morph {item.Name}" : $"texture {Path.GetFileName(item.Key)}";
        queue.Stage(Action, $"Extract {what} from {packageName}", steps);
        return null;
    }

    /// <summary>"Staged extracting Labia: on Apply its 2 files go to Custom\Atom\Person\Morphs\female_genitalia\K".</summary>
    public static string Notice(AssetItem item)
    {
        var folder = Path.GetDirectoryName(AssetGrouper.Normalize(item.Key).Replace('/', Path.DirectorySeparatorChar));
        var files = item.Files.Count == 1 ? "it goes" : $"its {item.Files.Count} files go";
        var name = item.Kind == AssetKind.Morph ? item.Name : Path.GetFileName(item.Key);
        return $"Staged extracting {name}: on Apply {files} to {folder} in your VaM folder";
    }
}
