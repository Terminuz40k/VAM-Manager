using VarManager.Core.Bridge;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Bridge;

/// <summary>D13-2: the plugin's requests, read without touching its file, done ones never again.</summary>
public class BridgeQueueTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _shared;

    public BridgeQueueTests()
    {
        _shared = Directory.CreateDirectory(_temp.Combine("VaM", "Saves", "PluginData", "VarManager")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private string WriteQueue(string json)
    {
        var path = Path.Combine(_shared, PluginQueueFile.FileName);
        File.WriteAllText(path, json);
        return path;
    }

    // The plugin writes SimpleJSON: numbers and booleans as strings.
    private const string Queue = """
        { "schemaVersion" : "1", "actions" : [
          { "id" : "a1", "type" : "addTag", "package" : "Kestrel.Hana", "tag" : "blonde", "createdAt" : "2026-11-04T08:00:00+01:00" },
          { "id" : "a2", "type" : "debloat", "package" : "Kestrel.Hana.1", "createdAt" : "2026-11-04T08:01:00+01:00" },
          { "id" : "a3", "type" : "rating", "package" : "Kestrel.Hana", "rating" : "4", "createdAt" : "2026-11-04T07:59:00+01:00" },
        ] }
        """;

    [Fact]
    public void Requests_are_read_oldest_first()
    {
        WriteQueue(Queue);

        var pending = new BridgeQueue(_shared).ReadPending();

        Assert.Equal(["a3", "a1", "a2"], pending.Select(a => a.Id));
        Assert.Equal(4, pending[0].Rating);
        Assert.Equal("blonde", pending[1].Tag);
    }

    [Fact]
    public void Processed_entries_are_marked_done_and_never_re_run()
    {
        WriteQueue(Queue);
        var queue = new BridgeQueue(_shared);
        queue.MarkDone("a1", BridgeQueue.Applied, "Tagged.");
        queue.MarkDone("a2", BridgeQueue.Dismissed);
        queue.MarkDone("a2", BridgeQueue.Staged);

        // After a restart, and with the plugin still listing them.
        var again = new BridgeQueue(_shared).ReadPending();

        Assert.Equal(["a3"], again.Select(a => a.Id));
        var done = new BridgeQueue(_shared).DoneIds();
        Assert.Equal(["a1", "a2"], done.Order());
        Assert.Contains("\"outcome\": \"dismissed\"", File.ReadAllText(Path.Combine(_shared, PluginQueueDoneFile.FileName)));
    }

    [Fact]
    public void The_plugins_file_is_never_changed_even_when_broken()
    {
        var path = WriteQueue("{ not json");
        var before = File.ReadAllBytes(path);

        var queue = new BridgeQueue(_shared);
        var pending = queue.ReadPending();

        Assert.Empty(pending);
        Assert.StartsWith("The plugin's queue.json couldn't be read", queue.Problem);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([PluginQueueFile.FileName], Directory.GetFiles(_shared).Select(Path.GetFileName));
    }

    [Fact]
    public void A_queue_from_a_newer_version_is_left_alone()
    {
        WriteQueue("""{ "schemaVersion" : 2, "actions" : [ { "id" : "x", "type" : "debloat", "package" : "A.B.1" } ] }""");
        var queue = new BridgeQueue(_shared);

        Assert.Empty(queue.ReadPending());
        Assert.Contains("newer version", queue.Problem);
    }

    [Fact]
    public void No_queue_file_means_no_requests() =>
        Assert.Empty(new BridgeQueue(_shared).ReadPending());
}
