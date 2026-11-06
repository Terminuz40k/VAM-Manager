using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P6-3: the names handed to VaM's Hub downloader.</summary>
public class HubListTests
{
    [Fact]
    public void Exact_versions_stay_and_minimums_ask_for_the_newest()
    {
        var names = HubList.Names(["Gone.Hair.2", "Moss.Skin.min12", "Moss.Skin.latest", "gone.hair.2", "not a package"]);

        Assert.Equal(["Gone.Hair.2", "Moss.Skin.latest"], names);
    }

    [Fact]
    public void The_copy_list_has_one_name_per_line()
    {
        Assert.Equal("Gone.Hair.2\nMoss.Skin.latest", HubList.Text(["Gone.Hair.2", "Moss.Skin.latest"]));
        Assert.Equal("", HubList.Text([]));
    }
}
