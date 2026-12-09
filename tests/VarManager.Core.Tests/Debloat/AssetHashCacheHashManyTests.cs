using System.Security.Cryptography;
using System.Text;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Debloat;

/// <summary>D18-2: several entries of one package hashed with one zip open, cached like <see cref="AssetHashCache.Hash"/>.</summary>
public class AssetHashCacheHashManyTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Hashes_asset_entries_skips_unknown_ones_and_is_saved_for_next_time()
    {
        var addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        var data = _temp.Combine("Data");
        new VarBuilder("Gale", "Pack", 1)
            .AddFile("Custom/Atom/Person/Morphs/female/Gale/A.vmb", "aaaa")
            .AddFile("Custom/Atom/Person/Morphs/female/Gale/B.vmb", "bbbb")
            .Build(addon);
        var service = new LibraryService(new IndexStore(data));
        await service.RefreshAsync(new ScanLocations(addon, null, null));
        var package = Assert.Single(service.Current.Records);
        var cache = new AssetHashCache(data);

        var hashes = cache.HashMany(package, ["Custom/Atom/Person/Morphs/female/Gale/A.vmb", "custom/atom/person/morphs/female/gale/b.vmb", "meta.json", "Nope.vmb"]);
        cache.Save();

        Assert.Equal(2, hashes.Count);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("aaaa"))).ToLowerInvariant(), hashes["Custom/Atom/Person/Morphs/female/Gale/A.vmb"]);
        var reloaded = new AssetHashCache(data);
        Assert.All(reloaded.Entries(package), e => Assert.NotNull(e.Sha256));
    }
}
