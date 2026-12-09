using VarManager.Core.Data;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.User;

/// <summary>T8-1: texture set favorites in user.json.</summary>
public class UserTextureSetFavoriteTests : IDisposable
{
    private const string Key = "Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap";
    private const string SceneKey = "Moss.Duo:/Saves/scene/Duo.json#Person#2";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Folder => _temp.Combine("VarManagerData");

    private UserStore Store()
    {
        var store = new UserStore(Folder);
        store.Load();
        return store;
    }

    [Fact]
    public void A_favorite_is_saved_at_once_and_matched_without_case()
    {
        var store = Store();
        var reported = new List<IReadOnlyCollection<string>>();
        store.TextureSetFavoritesChanged += (_, keys) => reported.Add(keys);
        var packageChanges = 0;
        store.Changed += (_, _) => packageChanges++;

        store.SetTextureSetFavorite([Key, SceneKey, Key.ToUpperInvariant()], true);

        Assert.Equal([Key, SceneKey], Assert.Single(reported));
        Assert.Equal(0, packageChanges);
        var reloaded = Store();
        Assert.True(reloaded.IsTextureSetFavorite(Key.ToLowerInvariant()));
        Assert.Equal([Key, SceneKey], reloaded.TextureSetFavorites());
        // A texture set favorite isn't a package favorite.
        Assert.False(reloaded.IsFavorite("Kestrel.Hana"));
    }

    [Fact]
    public void Unmarking_the_last_one_leaves_the_field_out_of_the_file()
    {
        var store = Store();
        store.SetTextureSetFavorite([Key], true);
        Assert.Contains("textureSetFavorites", File.ReadAllText(store.FilePath));

        store.SetTextureSetFavorite([Key], false);

        Assert.False(Store().IsTextureSetFavorite(Key));
        Assert.DoesNotContain("textureSetFavorites", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void No_change_saves_nothing_and_reports_nothing()
    {
        var store = Store();
        var reported = 0;
        store.TextureSetFavoritesChanged += (_, _) => reported++;

        store.SetTextureSetFavorite([Key], false);
        store.SetTextureSetFavorite(["", "  "], true);

        Assert.Equal(0, reported);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void Hand_edited_keys_are_tidied_on_load_and_the_rest_of_the_file_is_kept()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, UserStore.FileName), $$"""
            {
              "schemaVersion": 1,
              "packages": { "Kestrel.Hana": { "favorite": true, "tags": [ "keep" ] } },
              "textureSetFavorites": [ " {{Key}} ", "{{Key.ToLowerInvariant()}}", "", "{{SceneKey}}" ],
              "fromANewerVersion": { "x": 1 }
            }
            """);

        var store = Store();
        Assert.Equal([Key, SceneKey], store.TextureSetFavorites());

        store.SetTextureSetFavorite([SceneKey], false);

        var reloaded = Store();
        Assert.Equal([Key], reloaded.TextureSetFavorites());
        Assert.True(reloaded.IsFavorite("Kestrel.Hana"));
        Assert.Equal(["keep"], reloaded.Tags("Kestrel.Hana"));
        Assert.Contains("fromANewerVersion", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void An_older_version_keeps_the_favorites_it_doesnt_know()
    {
        Store().SetTextureSetFavorite([Key], true);

        // An older version reads user.json into a file type without the field: it lands in Extra and is written back.
        var old = DataFile.Load(Path.Combine(Folder, UserStore.FileName), () => new OlderUserFile(), 1).Value;
        Assert.NotNull(old.Extra);
        DataFile.Save(Path.Combine(Folder, UserStore.FileName), old);

        Assert.True(Store().IsTextureSetFavorite(Key));
    }

    /// <summary>user.json's shape before T8-1: the fields 0.9.7 knew, plus the catch-all for newer ones.</summary>
    private sealed class OlderUserFile : IVersionedData
    {
        public int SchemaVersion { get; set; } = 1;

        public Dictionary<string, PackageUserData> Packages { get; set; } = [];

        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, System.Text.Json.JsonElement>? Extra { get; set; }
    }
}
