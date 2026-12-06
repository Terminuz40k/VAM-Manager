using VarManager.App.Sections;
using VarManager.Core.Debloat;
using VarManager.Core.Index;

namespace VarManager.App.Tests.Sections;

/// <summary>R1-4: a bundled item whose original is archived says so and opens that package.</summary>
public class BundledItemArchiveTests
{
    [Fact]
    public void An_archived_original_is_named_and_opened_instead_of_searching_the_Hub()
    {
        var archived = new IndexRecord { Path = @"D:\Archive\Moss\Moss.Dresses.1.var", Location = PackageLocation.Archive, FullName = "Moss.Dresses.1", Creator = "Moss", Package = "Dresses", Version = 1 };
        var item = new BundledItem(new AssetItem(AssetKind.Clothing, "Custom/Clothing/Female/Moss/Dress/Dress.vam", ["Custom/Clothing/Female/Moss/Dress/Dress.vam"]),
            MatchStatus.Unmatched, null, 10, "Moss", IsOwn: false, Archived: archived);
        IndexRecord? opened = null;

        var vm = new BundledItemViewModel(item, "Kestrel", r => opened = r, _ => { });

        Assert.Equal("Original in your archive: Moss.Dresses.1. Open it to restore it", vm.Status);
        Assert.False(vm.CanSearchHub);
        Assert.True(vm.CanOpenOriginal);
        vm.OpenOriginalCommand!.Execute(null);
        Assert.Same(archived, opened);
    }
}
