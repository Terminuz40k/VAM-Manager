using VarManager.Core.Bridge;
using VarManager.Core.Shared;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Shared;

/// <summary>P2-3: the plugin's queue.json, read by the desktop app exactly as written (a contract test).</summary>
public class PluginQueueTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 23, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();
    private readonly string _shared;

    public PluginQueueTests() => _shared = Directory.CreateDirectory(_temp.Combine("PluginData", "VarManager")).FullName;

    public void Dispose() => _temp.Dispose();

    private string QueueFile => Path.Combine(_shared, "queue.json");

    private string Requests()
    {
        var tag = PluginQueue.NewRequest(PluginQueue.AddTag, "Kestrel.Hana", Now);
        tag.Tag = "blonde";
        var favorite = PluginQueue.NewRequest(PluginQueue.FavoriteType, "Kestrel.Hana", Now.AddMinutes(1));
        favorite.Favorite = true;
        var rating = PluginQueue.NewRequest(PluginQueue.RatingType, "Kestrel.Hana.1", Now.AddMinutes(2));
        rating.Rating = 4;
        var strip = PluginQueue.NewRequest(PluginQueue.Strip, "Kestrel.Hana.1", Now.AddMinutes(3));
        strip.Dependencies = ["Gone.Skin.1", "Gone.Hair.2"];
        var queue = PluginQueue.Append(null!, tag);
        queue = PluginQueue.Append(queue, favorite);
        queue = PluginQueue.Append(queue, rating);
        return PluginQueue.Append(queue, strip);
    }

    [Fact]
    public void The_desktop_app_reads_every_request_the_plugin_writes()
    {
        File.WriteAllText(QueueFile, Requests());

        var read = new BridgeQueue(_shared).ReadPending();

        Assert.Equal([PluginActionTypes.AddTag, PluginActionTypes.Favorite, PluginActionTypes.Rating, PluginActionTypes.Strip], read.Select(a => a.Type));
        Assert.All(read, a => Assert.Equal(32, a.Id.Length));
        Assert.Equal("blonde", read[0].Tag);
        Assert.True(read[1].Favorite);
        Assert.Equal(4, read[2].Rating);
        Assert.Equal(["Gone.Skin.1", "Gone.Hair.2"], read[3].Dependencies);
        Assert.Equal(Now.AddMinutes(3), read[3].CreatedAt);
        Assert.Null(new BridgeQueue(_shared).Problem);
    }

    [Fact]
    public void Requests_the_desktop_app_reports_done_are_no_longer_pending_and_can_be_pruned()
    {
        var queue = Requests();
        File.WriteAllText(QueueFile, queue);
        var desktop = new BridgeQueue(_shared);
        var first = desktop.ReadPending()[0];
        desktop.MarkDone(first.Id, BridgeQueue.Applied, "Tagged.");
        var done = File.ReadAllText(Path.Combine(_shared, "queue-done.json"));

        var pending = PluginQueue.Pending(queue, done);
        var outcome = PluginQueue.Outcomes(done)[first.Id];
        var pruned = PluginQueue.Prune(queue, done);

        Assert.Equal(3, pending.Count);
        Assert.DoesNotContain(pending, r => r.Id == first.Id);
        Assert.Equal(("applied", "Tagged."), (outcome.Outcome, outcome.Message));
        Assert.Equal(3, PluginQueue.Pending(pruned, "").Count);
        Assert.Equal(3, new BridgeQueue(_shared).ReadPending().Count);
    }

    [Fact]
    public void An_unreadable_queue_is_never_overwritten_and_reads_as_empty()
    {
        Assert.Throws<FormatException>(() => PluginQueue.Append("{ broken", PluginQueue.NewRequest(PluginQueue.Debloat, "A.B.1", Now)));
        Assert.Throws<FormatException>(() => PluginQueue.Append("[ ]", PluginQueue.NewRequest(PluginQueue.Debloat, "A.B.1", Now)));
        Assert.Empty(PluginQueue.Pending("{ broken", ""));
        Assert.Empty(PluginQueue.Outcomes("{ broken"));
    }

    [Fact]
    public void Requests_the_desktop_app_wrote_by_hand_or_as_strings_are_kept_when_appending()
    {
        const string existing = """{ "schemaVersion" : "1", "actions" : [ { "id" : "x1", "type" : "rating", "package" : "A.B", "rating" : "3", "extra" : "kept" } ] }""";

        var queue = PluginQueue.Append(existing, PluginQueue.NewRequest(PluginQueue.Debloat, "A.B.1", Now));
        var pending = PluginQueue.Pending(queue, "");

        Assert.Equal(["x1", pending[1].Id], pending.Select(r => r.Id));
        Assert.Equal(3, pending[0].Rating);
        Assert.Contains("\"extra\" : \"kept\"", queue);
    }

    [Fact]
    public void Pending_tags_favorites_and_ratings_show_on_the_look_at_once()
    {
        var index = new PluginIndex
        {
            Looks =
            [
                new PluginLook { FullName = "Kestrel.Hana.1", PackageId = "Kestrel.Hana", Tags = ["old", "Blonde"] },
                new PluginLook { FullName = "Kestrel.Hana.2", PackageId = "Kestrel.Hana" },
                new PluginLook { FullName = "Gale.Bob.3", PackageId = "Gale.Bob" },
            ],
        };
        var pending = PluginQueue.Pending(Requests(), "");
        var untag = PluginQueue.NewRequest(PluginQueue.RemoveTag, "kestrel.hana", Now.AddMinutes(9));
        untag.Tag = "OLD";
        pending.Add(untag);

        PluginQueue.ShowPending(index, pending);

        var hana1 = index.Looks[0];
        Assert.True(hana1.Favorite);
        Assert.Equal(4, hana1.Rating);
        Assert.Equal(["Blonde"], hana1.Tags);
        Assert.True(index.Looks[1].Favorite);
        Assert.Equal(0, index.Looks[1].Rating);
        Assert.Equal(["blonde"], index.Looks[1].Tags);
        Assert.False(index.Looks[2].Favorite);
    }
}
