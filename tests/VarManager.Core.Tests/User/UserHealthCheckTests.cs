using System.Text.Json.Nodes;
using VarManager.Core.Data;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.User;

/// <summary>D18-5: the health check's ignore list and last run date, kept in user.json.</summary>
public class UserHealthCheckTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string DataFolder => _temp.Combine("VarManagerData");

    private string FilePath => Path.Combine(DataFolder, UserStore.FileName);

    private UserStore Store()
    {
        var store = new UserStore(DataFolder);
        store.Load();
        return store;
    }

    [Fact]
    public void Ignored_problems_and_the_last_run_survive_a_restart()
    {
        var store = Store();
        var raised = 0;
        store.HealthIgnoredChanged += (_, _) => raised++;
        var when = new DateTimeOffset(2026, 12, 10, 14, 2, 0, TimeSpan.FromHours(1));

        store.SetHealthIgnored(["old-version|Gale.Bob.1", "note|Kestrel.Hana"], true);
        store.SetHealthLastRun(when);

        Assert.Equal(1, raised);
        var reloaded = Store();
        Assert.Equal(new HashSet<string> { "old-version|Gale.Bob.1", "note|Kestrel.Hana" }, reloaded.HealthIgnored());
        Assert.Contains("OLD-VERSION|gale.bob.1", reloaded.HealthIgnored());
        Assert.Equal(when, reloaded.HealthLastRun());
    }

    [Fact]
    public void Stop_ignoring_removes_the_key_and_an_empty_list_is_left_out_of_the_file()
    {
        var store = Store();
        store.SetHealthIgnored(["security|Synth.Risky.1"], true);

        store.SetHealthIgnored(["SECURITY|synth.risky.1"], false);

        Assert.Empty(Store().HealthIgnored());
        var saved = JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.Null(saved["healthCheck"]!["ignored"]);
    }

    [Fact]
    public void Ignoring_twice_or_blank_keys_changes_nothing()
    {
        var store = Store();
        store.SetHealthIgnored(["duplicate|Lark.Dup.1"], true);
        var raised = 0;
        store.HealthIgnoredChanged += (_, _) => raised++;

        store.SetHealthIgnored(["Duplicate|lark.dup.1", " ", ""], true);

        Assert.Equal(0, raised);
        Assert.Single(Store().HealthIgnored());
    }

    [Fact]
    public void A_user_json_without_the_health_check_loads_and_leaves_it_out_when_saved()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(FilePath, """{ "schemaVersion": 1, "packages": { "Kestrel.Hana": { "favorite": true } } }""");
        var store = Store();

        Assert.Empty(store.HealthIgnored());
        Assert.Null(store.HealthLastRun());
        store.SetFavorite(["Gale.Bob"], true);

        var saved = JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.Null(saved["healthCheck"]);
        Assert.True(saved["packages"]!["Kestrel.Hana"]!["favorite"]!.GetValue<bool>());
    }

    [Fact]
    public void Duplicate_and_blank_keys_in_the_file_are_tidied_and_newer_fields_kept()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(FilePath, """
            { "schemaVersion": 1,
              "healthCheck": { "ignored": [ "note|Kestrel.Hana", "NOTE|kestrel.hana", "  ", "bloat|Gale.Look.1" ],
                               "futureSetting": { "level": 2 } } }
            """);
        var store = Store();

        Assert.Equal(2, store.HealthIgnored().Count);
        store.SetHealthLastRun(DateTimeOffset.UnixEpoch);

        var saved = JsonNode.Parse(File.ReadAllText(FilePath))!;
        Assert.Equal("""{"level":2}""", saved["healthCheck"]!["futureSetting"]!.ToJsonString());
        Assert.Equal(DataFileLoadStatus.Loaded, new UserStore(DataFolder).Load().Status);
    }

    [Theory]
    [InlineData("""{ "lastRun": "garbage", "ignored": [ "note|A.B" ] }""", 1)]
    [InlineData("\"x\"", 0)]
    [InlineData("""{ "ignored": [ 1, null, { "k": 2 }, "note|A.B" ] }""", 1)]
    [InlineData("""{ "ignored": "note|A.B" }""", 0)]
    [InlineData("null", 0)]
    public void A_bad_value_in_the_health_check_is_dropped_and_everything_else_loads(string health, int ignored)
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(FilePath, $$"""{ "schemaVersion": 1, "packages": { "Kestrel.Hana": { "favorite": true, "tags": [ "keep" ] } }, "healthCheck": {{health}} }""");

        var store = new UserStore(DataFolder);

        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.True(store.IsFavorite("Kestrel.Hana"));
        Assert.Equal(["keep"], store.Tags("Kestrel.Hana"));
        Assert.Equal(ignored, store.HealthIgnored().Count);
        Assert.Null(store.HealthLastRun());
        Assert.Equal([UserStore.FileName], Directory.GetFiles(DataFolder).Select(Path.GetFileName));
    }
}
