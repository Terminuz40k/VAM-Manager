using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.User;

/// <summary>T6-3: the material choice per texture set in user.json.</summary>
public class UserTextureSetMaterialTests : IDisposable
{
    private const string Key = "Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap";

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
    public void A_choice_is_saved_at_once_and_matched_without_case()
    {
        var store = Store();
        Assert.Null(store.TextureSetMaterial(Key));

        store.SetTextureSetMaterial(Key, "set");

        Assert.Equal("set", Store().TextureSetMaterial(Key.ToUpperInvariant()));
    }

    [Fact]
    public void The_default_choice_is_not_stored()
    {
        var store = Store();
        store.SetTextureSetMaterial(Key, "set");
        store.SetTextureSetMaterial(Key, "character");

        Assert.Null(Store().TextureSetMaterial(Key));
        Assert.DoesNotContain("textureSetMaterials", File.ReadAllText(store.FilePath), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_file_without_choices_leaves_the_field_out()
    {
        var store = Store();
        store.SetTextureSetFavorite([Key], true);

        Assert.DoesNotContain("textureSetMaterials", File.ReadAllText(store.FilePath), StringComparison.OrdinalIgnoreCase);
    }
}
