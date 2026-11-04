using VarManager.Core.Data;

namespace VarManager.Core.Bridge;

/// <summary>What the plugin can ask for (docs/bridge.md, "queue.json").</summary>
public static class PluginActionTypes
{
    public const string Debloat = "debloat";
    public const string RestoreFromArchive = "restoreFromArchive";
    public const string Strip = "strip";
    public const string AddTag = "addTag";
    public const string RemoveTag = "removeTag";
    public const string Favorite = "favorite";
    public const string Rating = "rating";
}

/// <summary>One request from the plugin. Only the fields its type needs are set.</summary>
public sealed class PluginAction
{
    /// <summary>Unique per request; the plugin makes it (a GUID is fine). Done ids are never run again.</summary>
    public string Id { get; set; } = "";

    public string Type { get; set; } = "";

    /// <summary>The package, as "Creator.Package.Version" (or "Creator.Package" for tags, favorite, rating).</summary>
    public string Package { get; set; } = "";

    public string? Tag { get; set; }

    public bool? Favorite { get; set; }

    public int? Rating { get; set; }

    /// <summary>For strip: the dependencies to remove from meta.json.</summary>
    public List<string> Dependencies { get; set; } = [];

    public DateTimeOffset? CreatedAt { get; set; }
}

/// <summary>Contents of queue.json, written by the plugin; the desktop app only reads it.</summary>
public sealed class PluginQueueFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "queue.json";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<PluginAction> Actions { get; set; } = [];
}

/// <summary>What became of one request.</summary>
public sealed class PluginActionDone
{
    public string Id { get; set; } = "";

    /// <summary>"staged" (in the pending queue), "applied" (user data, at once), "dismissed" or "failed".</summary>
    public string Outcome { get; set; } = "";

    public string? Message { get; set; }

    public DateTimeOffset At { get; set; }
}

/// <summary>Contents of queue-done.json, written by the desktop app: every request it has dealt with.</summary>
public sealed class PluginQueueDoneFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "queue-done.json";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<PluginActionDone> Done { get; set; } = [];
}

/// <summary>
/// Reads the plugin's requests (D13-2) and records what became of them. The desktop app never
/// writes the plugin's queue.json: it keeps its own queue-done.json beside it, so neither side
/// can overwrite the other. A request whose id is in queue-done.json is never shown or run again.
/// </summary>
public sealed class BridgeQueue
{
    public const string Staged = "staged";
    public const string Applied = "applied";
    public const string Dismissed = "dismissed";
    public const string Failed = "failed";

    private readonly string _folder;
    private readonly object _gate = new();

    public BridgeQueue(string sharedFolder)
    {
        _folder = sharedFolder;
    }

    private string QueuePath => Path.Combine(_folder, PluginQueueFile.FileName);

    private string DonePath => Path.Combine(_folder, PluginQueueDoneFile.FileName);

    /// <summary>Why queue.json couldn't be read on the last <see cref="ReadPending"/>, if it couldn't.</summary>
    public string? Problem { get; private set; }

    /// <summary>The requests not dealt with yet, oldest first. Reads the disk; call on start and Refresh.</summary>
    public IReadOnlyList<PluginAction> ReadPending()
    {
        Problem = null;
        if (!File.Exists(QueuePath))
            return [];
        // Read only: the plugin owns this file, so it is never moved, rewritten or locked here.
        PluginQueueFile? queue;
        try
        {
            using var stream = new FileStream(QueuePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            queue = System.Text.Json.JsonSerializer.Deserialize<PluginQueueFile>(stream, JsonDefaults.DataFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Problem = $"The plugin's queue.json couldn't be read: {ex.Message}";
            return [];
        }
        if (queue is null)
            return [];
        if (queue.SchemaVersion > PluginQueueFile.CurrentSchemaVersion)
        {
            Problem = "The plugin's queue.json is from a newer version; update Var Manager to read it.";
            return [];
        }
        var done = DoneIds();
        return (queue.Actions ?? [])
            .Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Id) && !done.Contains(a.Id))
            .DistinctBy(a => a.Id)
            .OrderBy(a => a.CreatedAt ?? DateTimeOffset.MinValue)
            .ToList();
    }

    /// <summary>Records what became of a request, so it is never run again.</summary>
    public void MarkDone(string id, string outcome, string? message = null)
    {
        lock (_gate)
        {
            var file = DataFile.Load(DonePath, () => new PluginQueueDoneFile(), PluginQueueDoneFile.CurrentSchemaVersion).Value;
            file.Done ??= [];
            if (file.Done.Any(d => d.Id == id))
                return;
            file.Done.Add(new PluginActionDone { Id = id, Outcome = outcome, Message = message, At = DateTimeOffset.Now });
            DataFile.Save(DonePath, file);
        }
    }

    public HashSet<string> DoneIds()
    {
        lock (_gate)
        {
            var file = DataFile.Load(DonePath, () => new PluginQueueDoneFile(), PluginQueueDoneFile.CurrentSchemaVersion).Value;
            return (file.Done ?? []).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        }
    }
}
