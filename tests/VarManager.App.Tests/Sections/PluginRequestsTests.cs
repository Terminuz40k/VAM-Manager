using VarManager.App.Sections;
using VarManager.Core.Bridge;

namespace VarManager.App.Tests.Sections;

/// <summary>D13-2: the plugin's requests on the Pending screen.</summary>
public sealed class PluginRequestsTests : IDisposable
{
    private readonly string _shared = Path.Combine(Path.GetTempPath(), "vm-bridge-" + Guid.NewGuid().ToString("N"));
    private readonly List<PluginAction> _accepted = [];

    public PluginRequestsTests()
    {
        Directory.CreateDirectory(_shared);
        File.WriteAllText(Path.Combine(_shared, PluginQueueFile.FileName), """
            { "schemaVersion" : 1, "actions" : [
              { "id" : "a1", "type" : "debloat", "package" : "Kestrel.Hana.1" },
              { "id" : "a2", "type" : "strip", "package" : "Kestrel.Hana.1", "dependencies" : [ "Moss.Junk.1" ] },
              { "id" : "a3", "type" : "favorite", "package" : "Kestrel.Hana", "favorite" : true }
            ] }
            """);
    }

    public void Dispose() => Directory.Delete(_shared, recursive: true);

    private PluginRequestsViewModel Create() => new(() => new BridgeQueue(_shared), action =>
    {
        _accepted.Add(action);
        return Task.FromResult((BridgeQueue.Staged, "Staged 1 look to de-bloat"));
    });

    [Fact]
    public async Task Requests_are_shown_in_words()
    {
        var vm = Create();
        await vm.ReloadAsync();

        Assert.Equal("The VaM plugin asks for 3 changes", vm.Header);
        Assert.Equal(["De-bloat Kestrel.Hana.1", "Strip Moss.Junk.1 from Kestrel.Hana.1", "Mark Kestrel.Hana as a favorite"], vm.Items.Select(i => i.Text));
        Assert.True(vm.Items[1].CanAccept);
        Assert.Equal("Accepting stages the strip; your strip settings apply.", vm.Items[1].Note);
    }

    [Fact]
    public async Task Accepting_carries_it_out_once_and_it_never_comes_back()
    {
        var vm = Create();
        await vm.ReloadAsync();

        vm.Items[0].AcceptCommand.Execute(null);
        await Task.Yield();

        Assert.Equal(["a1"], _accepted.Select(a => a.Id));
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal("De-bloat Kestrel.Hana.1: Staged 1 look to de-bloat", vm.Status);

        var reloaded = Create();
        await reloaded.ReloadAsync();
        Assert.DoesNotContain(reloaded.Items, i => i.Action.Id == "a1");
    }

    [Fact]
    public async Task Dismissing_records_it_without_running_it()
    {
        var vm = Create();
        await vm.ReloadAsync();

        vm.Items.Single(i => i.Action.Id == "a2").DismissCommand.Execute(null);

        Assert.Empty(_accepted);
        Assert.Contains("a2", new BridgeQueue(_shared).DoneIds());
        Assert.Equal(2, vm.Items.Count);
    }

    [Fact]
    public async Task Without_a_VaM_folder_there_is_nothing_to_show()
    {
        var vm = new PluginRequestsViewModel(() => null, _ => Task.FromResult(("", "")));
        await vm.ReloadAsync();

        Assert.False(vm.HasItems);
    }
}
