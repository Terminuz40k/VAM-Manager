using VarManager.Core.Index;
using VarManager.Core.Thumbnails;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Thumbnails;

public class ThumbnailCacheTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly ThumbnailCache _cache;

    public ThumbnailCacheTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        _cache = new ThumbnailCache(_temp.Combine("VarManagerData", "thumbs"));
    }

    public void Dispose() => _temp.Dispose();

    private static IndexRecord Record(string path)
    {
        var info = new FileInfo(path);
        return new IndexRecord { Path = path, Location = PackageLocation.AddonPackages, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc };
    }

    [Fact]
    public void Extracts_the_preset_image_into_the_thumbs_folder()
    {
        var path = new VarBuilder("Me", "Look", 1).AddScene("S").AddAppearancePreset("Look").AddTexture("skin").Build(_addon);
        var record = Record(path);
        Assert.Null(_cache.TryGetCached(record));

        var result = _cache.Get(record);

        Assert.Equal("Custom/Atom/Person/Appearance/Me/Look/Preset_Look.jpg", result.Entry);
        Assert.StartsWith(_cache.Directory, result.ImagePath);
        Assert.Equal(VarBuilder.TinyJpeg, File.ReadAllBytes(result.ImagePath!));
        var cached = _cache.TryGetCached(record)!;
        Assert.Equal(result.ImagePath, cached.ImagePath);
        Assert.Null(cached.Entry);
    }

    [Fact]
    public void A_texture_preview_is_rendered_once_and_cached_with_the_package()
    {
        var path = new VarBuilder("Me", "Skin", 1).AddTextureImage("S", "faceD.png", 8, 8).Build(_addon);
        var record = Record(path);
        var renders = 0;
        bool Render(Stream source, Stream target)
        {
            renders++;
            source.CopyTo(target);
            return true;
        }

        var result = _cache.GetRendered(record, "Custom/Atom/Person/Textures/Me/S/faceD.png", Render);
        var again = _cache.GetRendered(record, "/Custom/Atom/Person/Textures/Me/S/faceD.png", Render);

        Assert.Equal(1, renders);
        Assert.Equal(Images.Png(8, 8), File.ReadAllBytes(result.ImagePath!));
        Assert.Equal(result.ImagePath, again.ImagePath);
        // Its own key: the package's thumbnail isn't affected, and pruning keeps it with the package.
        Assert.Null(_cache.TryGetCached(record));
        Assert.Equal(0, _cache.Prune([record]));
    }

    [Fact]
    public void A_texture_over_the_size_cap_isnt_rendered()
    {
        var path = new VarBuilder("Me", "Skin", 1).AddTextureImage("S", "faceD.png", 64, 64).Build(_addon);
        var renders = 0;

        var result = _cache.GetRendered(Record(path), "Custom/Atom/Person/Textures/Me/S/faceD.png", (_, _) => { renders++; return true; }, maxBytes: 10);

        Assert.Null(result.ImagePath);
        Assert.Equal(0, renders);
    }

    [Fact]
    public void A_texture_that_cant_be_rendered_is_remembered_as_no_image()
    {
        var path = new VarBuilder("Me", "Skin", 1).AddTexture("broken").Build(_addon);
        var record = Record(path);
        var renders = 0;

        Assert.Null(_cache.GetRendered(record, "Custom/Atom/Person/Textures/Me/broken.jpg", (_, _) => { renders++; return false; }).ImagePath);
        Assert.Null(_cache.GetRendered(record, "Custom/Atom/Person/Textures/Me/broken.jpg", (_, _) => { renders++; return false; }).ImagePath);
        Assert.Null(_cache.GetRendered(record, "Custom/Atom/Person/Textures/Me/missing.jpg", (_, _) => { renders++; return true; }).ImagePath);

        Assert.Equal(1, renders);
        Assert.DoesNotContain(Directory.GetFiles(_cache.Directory), f => f.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void A_package_without_an_image_is_remembered_without_reopening_it()
    {
        var path = new VarBuilder("Me", "Hair", 1).AddHair("H").AddTexture("t").Build(_addon);
        var record = Record(path);

        Assert.Null(_cache.Get(record).ImagePath);

        File.Delete(path); // reading it again would now fail
        var cached = _cache.TryGetCached(record);
        Assert.NotNull(cached);
        Assert.Null(cached.ImagePath);
    }

    [Fact]
    public void A_changed_package_gets_a_new_thumbnail_and_prune_drops_the_old_one()
    {
        var path = new VarBuilder("Me", "Scene", 1).AddScene("Old").Build(_addon);
        var before = Record(path);
        var oldImage = _cache.Get(before).ImagePath!;

        File.Delete(path);
        new VarBuilder("Me", "Scene", 1).AddAppearancePreset("New").AddFile("pad.bin", new byte[100]).Build(_addon);
        File.SetLastWriteTimeUtc(path, before.ModifiedUtc.AddMinutes(5));
        var after = Record(path);

        Assert.Null(_cache.TryGetCached(after));
        var result = _cache.Get(after);
        Assert.Equal("Custom/Atom/Person/Appearance/Me/New/Preset_New.jpg", result.Entry);
        Assert.NotEqual(oldImage, result.ImagePath);

        Assert.Equal(1, _cache.Prune([after]));
        Assert.False(File.Exists(oldImage));
        Assert.True(File.Exists(result.ImagePath));
    }

    [Fact]
    public void An_item_has_its_own_cache_entry()
    {
        var path = new VarBuilder("Me", "Looks", 1).AddAppearancePreset("A").AddAppearancePreset("B").Build(_addon);
        var record = Record(path);

        var first = _cache.Get(record);
        var b = _cache.Get(record, "Custom/Atom/Person/Appearance/Me/B/Preset_B.vap");

        Assert.Equal("Custom/Atom/Person/Appearance/Me/A/Preset_A.jpg", first.Entry);
        Assert.Equal("Custom/Atom/Person/Appearance/Me/B/Preset_B.jpg", b.Entry);
        Assert.NotEqual(first.ImagePath, b.ImagePath);
    }

    [Fact]
    public void A_broken_package_gives_no_image_and_is_not_cached()
    {
        var path = new VarBuilder("Me", "Broken", 1).AsBrokenZip().Build(_addon);
        var record = Record(path);

        Assert.Null(_cache.Get(record).ImagePath);
        Assert.Null(_cache.TryGetCached(record));
    }

    [Fact]
    public void The_package_itself_is_never_modified()
    {
        var path = new VarBuilder("Me", "Look", 1).AddAppearancePreset("Look").Build(_addon);
        var bytes = File.ReadAllBytes(path);
        var modified = File.GetLastWriteTimeUtc(path);

        _cache.Get(Record(path));

        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
        Assert.Single(Directory.GetFiles(_addon));
    }
}
