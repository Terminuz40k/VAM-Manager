using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>P2-4: packages VaM has that Var Manager's index doesn't know yet.</summary>
public class NewPackagesTests
{
    [Theory]
    [InlineData("AddonPackages/Sub/Kestrel.Hana.1.var", "Kestrel.Hana.1")]
    [InlineData("AddonPackages\\Kestrel.Hana.12.VAR", "Kestrel.Hana.12")]
    [InlineData("Kestrel.Hana.1", "Kestrel.Hana.1")]
    [InlineData("Kestrel.Hana.1:/Saves/scene", "Kestrel.Hana.1")]
    [InlineData("AddonPackages/readme.txt", null)]
    [InlineData("AddonPackages/Kestrel.Hana.var", null)]
    [InlineData("", null)]
    public void Paths_and_uids_give_the_package_full_name(string path, string? fullName)
    {
        Assert.Equal(fullName, NewPackages.FullName(path));
    }

    [Fact]
    public void Only_packages_the_index_does_not_list_count_ignoring_case()
    {
        var index = new PluginIndex { InstalledPackages = ["Kestrel.Hana.1", "Gale.Bob.3"], ListsInstalledPackages = true };

        var found = NewPackages.Find(
            ["AddonPackages/kestrel.hana.1.var", "AddonPackages/New/Moss.Skin.2.var", "Gale.Bob.3", "Moss.Skin.2", "AddonPackages/Zed.Look.1.var"], index);

        Assert.Equal(["Moss.Skin.2", "Zed.Look.1"], found);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "1 new package since Var Manager's last Refresh. Press Refresh in Var Manager to see them here.")]
    [InlineData(1234, "1,234 new packages since Var Manager's last Refresh. Press Refresh in Var Manager to see them here.")]
    public void The_notice_says_how_many_and_what_to_do(int count, string notice)
    {
        Assert.Equal(notice, NewPackages.Notice(count));
    }
}
