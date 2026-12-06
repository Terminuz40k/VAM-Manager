using VarManager.App.Sections;
using VarManager.Core.Debloat;
using VarManager.Core.Index;

namespace VarManager.App.Tests.Sections;

/// <summary>R1-6: "Extract to VaM" on a bundled morph or texture.</summary>
public class BundledItemExtractTests
{
    private static BundledItem Item(AssetKind kind, string[] files, MatchStatus status = MatchStatus.Unmatched) =>
        new(new AssetItem(kind, files[0], files), status,
            status == MatchStatus.Matched ? new IndexRecord { Path = @"C:\VaM\AddonPackages\Moss.Skins.1.var", FullName = "Moss.Skins.1", Location = PackageLocation.AddonPackages } : null,
            10, "Kestrel", IsOwn: status != MatchStatus.Matched);

    [Fact]
    public async Task A_morph_can_be_extracted_and_the_result_is_shown()
    {
        var morph = Item(AssetKind.Morph, ["Custom/Atom/Person/Morphs/female_genitalia/K/Labia.vmi", "Custom/Atom/Person/Morphs/female_genitalia/K/Labia.vmb"]);
        var asked = new List<BundledItem>();
        var vm = new BundledItemViewModel(morph, "Kestrel", _ => { }, extract: i =>
        {
            asked.Add(i);
            return Task.FromResult("Staged extracting Labia.vmi");
        });

        Assert.True(vm.CanExtract);
        Assert.False(vm.HasExtractNotice);
        Assert.Contains("its 2 files", vm.ExtractToolTip);
        Assert.Contains(Path.Combine("Morphs", "female_genitalia", "K"), vm.ExtractToolTip);

        await vm.ExtractAsync();

        Assert.Same(morph, Assert.Single(asked));
        Assert.Equal("Staged extracting Labia.vmi", vm.ExtractNotice);
        Assert.True(vm.HasExtractNotice);
    }

    [Fact]
    public void Hair_items_with_an_installed_original_and_panes_without_an_extractor_offer_nothing()
    {
        Task<string> Extract(BundledItem _) => Task.FromResult("");
        var texture = Item(AssetKind.Texture, ["Custom/Atom/Person/Textures/K/faceD.jpg"]);

        Assert.True(new BundledItemViewModel(texture, "Kestrel", _ => { }, extract: Extract).CanExtract);
        Assert.False(new BundledItemViewModel(texture, "Kestrel", _ => { }).CanExtract);
        Assert.False(new BundledItemViewModel(Item(AssetKind.Hair, ["Custom/Hair/Female/K/Bob/Bob.vam"]), "Kestrel", _ => { }, extract: Extract).CanExtract);
        Assert.False(new BundledItemViewModel(Item(AssetKind.Texture, ["Custom/Atom/Person/Textures/K/faceD.jpg"], MatchStatus.Matched), "Kestrel", _ => { }, extract: Extract).CanExtract);
    }
}
