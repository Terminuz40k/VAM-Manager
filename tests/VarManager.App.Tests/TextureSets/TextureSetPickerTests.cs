using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.TextureSets;
using VarManager.App.Thumbnails;
using VarManager.Core.Index;
using VarManager.Core.TextureSets;
using VarManager.Core.Thumbnails;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.App.Tests.TextureSets;

/// <summary>T8-1: the texture set picker T9-1 hosts, favorites first, and texture set thumbnails.</summary>
public class TextureSetPickerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly UserStore _user;
    private readonly List<TextureSetEntry> _sets;

    public TextureSetPickerTests()
    {
        _user = new UserStore(_temp.Combine("VarManagerData"));
        _user.Load();
        _sets =
        [
            Set("Kestrel.Hana", "Hana", "face", "torso"),
            Set("Moss.Base", "Base", "torso", "limbs"),
            Set("Ash.Tan", "Tan", "face") with { Character = "Lexi" },
        ];
    }

    public void Dispose() => _temp.Dispose();

    private static TextureSetEntry Set(string package, string label, params string[] zones)
    {
        var parts = package.Split('.');
        var record = new IndexRecord { Path = $@"C:\VaM\AddonPackages\{package}.1.var", Location = PackageLocation.AddonPackages, Creator = parts[0], Package = parts[1], Version = 1, FullName = package + ".1" };
        return new TextureSetEntry
        {
            Key = $"{package}:/Custom/Atom/Person/Appearance/{label}.vap",
            Kind = TextureSetKind.Preset,
            Label = label,
            Package = record,
            Source = $"Custom/Atom/Person/Appearance/{label}.vap",
            Maps = zones.Select(z => new TextureSetMap(z, "diffuse", $"SELF:/{z}D.jpg", record.Path + $":/{z}D.jpg", record, $"{z}D.jpg", 4096, 4096)).ToList(),
        };
    }

    private TextureSetPickerViewModel Picker() => new(() => _sets, _user, (_, _) => Task.FromResult<ImageSource?>(null));

    [Fact]
    public void Sets_are_listed_by_name_with_their_zones_and_resolution()
    {
        var picker = Picker();

        Assert.Equal(["Base", "Hana", "Tan"], picker.Items.Select(i => i.Label));
        var hana = picker.Items[1];
        Assert.Equal("Kestrel.Hana", hana.Origin);
        Assert.Equal("face, torso", hana.ZonesText);
        Assert.Equal("4096 px", hana.ResolutionText);
        Assert.Equal("K", hana.Thumbnail.Initials);
        Assert.Equal(3, picker.Total);
    }

    [Fact]
    public void Starring_a_set_saves_it_and_moves_it_to_the_top()
    {
        var picker = Picker();
        var tan = picker.Items.Single(i => i.Label == "Tan");

        tan.ToggleFavoriteCommand.Execute(null);

        Assert.True(tan.IsFavorite);
        Assert.Equal(["Tan", "Base", "Hana"], picker.Items.Select(i => i.Label));
        var reloaded = new UserStore(_temp.Combine("VarManagerData"));
        reloaded.Load();
        Assert.True(reloaded.IsTextureSetFavorite(tan.Key));
    }

    [Fact]
    public void Favorites_come_first_again_after_a_reload()
    {
        _user.SetTextureSetFavorite([_sets[0].Key], true);
        var picker = Picker();
        Assert.Equal("Hana", picker.Items[0].Label);
        Assert.True(picker.Items[0].IsFavorite);

        picker.Selected = picker.Items.Single(i => i.Label == "Base");
        _sets.RemoveAt(2);
        picker.Reload();

        Assert.Equal(["Hana", "Base"], picker.Items.Select(i => i.Label));
        Assert.Equal("Base", picker.Selected?.Label);
    }

    [Fact]
    public void Starring_keeps_the_pick_when_the_list_drops_it_while_the_items_are_replaced()
    {
        var picker = Picker();
        picker.Selected = picker.Items.Single(i => i.Label == "Hana");
        // What a ListBox bound to Selected does when its items are cleared (T9-1, seen in the sandbox).
        picker.Items.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                picker.Selected = null;
        };

        picker.Items.Single(i => i.Label == "Tan").ToggleFavoriteCommand.Execute(null);

        Assert.Equal("Hana", picker.Selected?.Label);
    }

    [Fact]
    public void A_favorite_changed_elsewhere_updates_the_list()
    {
        var picker = Picker();

        _user.SetTextureSetFavorite([_sets[1].Key], true);

        Assert.Equal("Base", picker.Items[0].Label);
        Assert.True(picker.Items[0].IsFavorite);
    }

    [Fact]
    public void The_filter_matches_name_package_character_and_zones()
    {
        var picker = Picker();

        picker.Filter = "lexi";
        Assert.Equal(["Tan"], picker.Items.Select(i => i.Label));
        picker.Filter = "moss limbs";
        Assert.Equal(["Base"], picker.Items.Select(i => i.Label));
        picker.Selected = picker.Items[0];
        picker.Filter = "kestrel";
        Assert.Equal(["Hana"], picker.Items.Select(i => i.Label));
        Assert.Null(picker.Selected);
        picker.Filter = "";
        Assert.Equal(3, picker.Items.Count);
    }

    [Fact]
    public void A_texture_preview_is_a_small_JPEG()
    {
        using var source = new MemoryStream(Images.Png(1024, 512));
        using var target = new MemoryStream();

        Assert.True(ThumbnailLoader.RenderPreview(source, target));

        target.Position = 0;
        var frame = new JpegBitmapDecoder(target, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(ThumbnailLoader.TexturePreviewWidth, frame.PixelWidth);
        Assert.Equal(ThumbnailLoader.TexturePreviewWidth / 2, frame.PixelHeight);
        Assert.False(ThumbnailLoader.RenderPreview(new MemoryStream(Images.JpegHeader(64, 64)), new MemoryStream()));
        // Over the cap: not buffered, not decoded.
        Assert.False(ThumbnailLoader.RenderPreview(new MemoryStream(new byte[ThumbnailLoader.MaxPreviewBytes + 1]), new MemoryStream()));
    }

    [Fact]
    public async Task A_set_shows_its_presets_image_or_else_its_diffuse_map()
    {
        var addon = Directory.CreateDirectory(_temp.Combine("AddonPackages")).FullName;
        var path = new VarBuilder("Kestrel", "Hana", 1)
            .AddTextureImage("Skin", "faceD.png", 512, 256, out var face)
            .AddTexturedPreset("WithImage", new Dictionary<string, string> { ["faceDiffuseUrl"] = face })
            .AddTexturedPreset("NoImage", new Dictionary<string, string> { ["faceDiffuseUrl"] = face }, thumbnail: false)
            .Build(addon);
        var index = new LibraryScanner().FullScan(new ScanLocations(addon, null, null)).Index!;
        var loader = new ThumbnailLoader(new ThumbnailCache(_temp.Combine("VarManagerData", "thumbs")));
        var sets = TextureSetCatalog.Build(index, null, null);

        var withImage = await loader.LoadTextureSetAsync(sets.Single(s => s.Label == "WithImage"), 64, CancellationToken.None);
        var noImage = await loader.LoadTextureSetAsync(sets.Single(s => s.Label == "NoImage"), 64, CancellationToken.None);

        // The preset's own square .jpg, and a preview made from the 2:1 face map, both decoded 64 px wide.
        Assert.Equal(64, ((BitmapSource)withImage!).PixelHeight);
        Assert.Equal(32, ((BitmapSource)noImage!).PixelHeight);
        Assert.Contains(path, sets[0].Maps[0].Input);
    }
}
