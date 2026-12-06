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
    public static string? Stage(PendingQueue queue, string package, string packageName, AssetItem item, string vamRoot, string? group = null)
    {
        var skip = Check(queue, item, vamRoot, out var problem);
        if (skip != Skip.None)
            return problem;
        var steps = item.Files
            .Select(file => PendingStep.Extract(Path.GetFullPath(package), AssetGrouper.Normalize(file), Destination(vamRoot, file)))
            .ToList();
        var what = item.Kind == AssetKind.Morph ? $"morph {item.Name}" : $"texture {Path.GetFileName(item.Key)}";
        queue.Stage(Action, $"Extract {what} from {packageName}", steps, group: group);
        return null;
    }

    /// <summary>
    /// Stages every morph and texture in <paramref name="items"/> (R1-9), one entry each, grouped on
    /// the Pending screen as "Extract &lt;folder&gt; from &lt;package&gt;". What can't be staged is skipped
    /// and counted; nothing is ever overwritten.
    /// </summary>
    public static ExtractBatch StageAll(PendingQueue queue, string package, string packageName, IEnumerable<AssetItem> items, string vamRoot, string folder)
    {
        var group = $"Extract {folder} from {packageName}";
        int staged = 0, onDisk = 0, queued = 0, other = 0;
        foreach (var item in items.Where(CanExtract))
        {
            switch (Check(queue, item, vamRoot, out _))
            {
                case Skip.None:
                    Stage(queue, package, packageName, item, vamRoot, group);
                    staged++;
                    break;
                case Skip.OnDisk:
                    onDisk++;
                    break;
                case Skip.Queued:
                    queued++;
                    break;
                default:
                    other++;
                    break;
            }
        }
        return new ExtractBatch(staged, onDisk, queued, other);
    }

    /// <summary>"Staged 12 to extract: on Apply they go to the same paths in your VaM folder · 1 already in your VaM folder".</summary>
    public static string Notice(ExtractBatch batch)
    {
        var parts = new List<string>
        {
            batch.Staged == 0 ? "Nothing new to extract"
                : $"Staged {batch.Staged:N0} to extract: on Apply {(batch.Staged == 1 ? "it goes" : "they go")} to the same paths in your VaM folder",
        };
        if (batch.OnDisk > 0)
            parts.Add($"{batch.OnDisk:N0} already in your VaM folder, never overwritten");
        if (batch.Queued > 0)
            parts.Add($"{batch.Queued:N0} already in the queue");
        if (batch.Other > 0)
            parts.Add($"{batch.Other:N0} skipped: the path would leave the VaM folder");
        return string.Join(" · ", parts);
    }

    private enum Skip
    {
        None,
        OnDisk,
        Queued,
        Outside,
        NotExtractable,
    }

    private static Skip Check(PendingQueue queue, AssetItem item, string vamRoot, out string? problem)
    {
        problem = null;
        if (!CanExtract(item))
        {
            problem = "Only morphs and textures can be extracted.";
            return Skip.NotExtractable;
        }
        var root = Path.GetFullPath(vamRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var queued = queue.Entries.Where(e => e.Action == Action).SelectMany(e => e.Steps)
            .Select(s => s.Destination).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in item.Files)
        {
            var destination = Destination(vamRoot, file);
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                problem = $"{file} would land outside the VaM folder.";
                return Skip.Outside;
            }
            if (queued.Contains(destination))
            {
                problem = "It's already in the queue.";
                return Skip.Queued;
            }
            if (File.Exists(destination))
            {
                problem = $"{Path.GetFileName(destination)} is already in your VaM folder; it's never overwritten.";
                return Skip.OnDisk;
            }
        }
        return Skip.None;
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

/// <summary>What a folder's Extract to VaM staged and skipped (R1-9).</summary>
public sealed record ExtractBatch(int Staged, int OnDisk, int Queued, int Other);
