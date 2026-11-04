using VarManager.Core.Bridge;
using VarManager.Core.Index;
using VarManager.Core.Shared;
using VarManager.Core.Strip;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Strip;

/// <summary>P6-2: a strip the plugin asks for reaches the desktop app and names what the package lists itself.</summary>
public class PluginStripRequestTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static IndexRecord Package(params string[] dependencies) => new()
    {
        Path = @"C:\VaM\AddonPackages\Kestrel.Hana.1.var",
        Location = PackageLocation.AddonPackages,
        FullName = "Kestrel.Hana.1",
        Dependencies = dependencies,
    };

    [Fact]
    public void Only_dependencies_the_package_lists_itself_are_stripped_as_it_spells_them()
    {
        var package = Package("gone.skin.1", "Gale.Bob.latest", "Kept.Thing.2");

        Assert.Equal(["gone.skin.1", "Gale.Bob.latest"], PluginStripRequest.TopLevel(package, ["Gone.Skin.1", "Gale.Bob.latest", "Only.Nested.3"]));
        Assert.Empty(PluginStripRequest.TopLevel(package, ["Only.Nested.3"]));
    }

    [Fact]
    public void A_strip_request_written_by_the_plugin_is_read_with_its_dependencies()
    {
        var shared = Directory.CreateDirectory(_temp.Combine("shared")).FullName;
        var request = PluginQueue.NewRequest(PluginQueue.Strip, "Kestrel.Hana.1", DateTimeOffset.Now);
        request.Dependencies = ["Gone.Skin.1"];
        File.WriteAllText(Path.Combine(shared, "queue.json"), PluginQueue.Append(null!, request));

        var read = Assert.Single(new BridgeQueue(shared).ReadPending());

        Assert.Equal(PluginActionTypes.Strip, read.Type);
        Assert.Equal(["Gone.Skin.1"], PluginStripRequest.TopLevel(Package("Gone.Skin.1", "Kept.Thing.2"), read.Dependencies));
    }
}
