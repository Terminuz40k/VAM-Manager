using VarManager.Core.TextureSets;

namespace VarManager.Core.Tests.TextureSets;

/// <summary>T8-1: slot keys, and zones and maps guessed from synthetic file names.</summary>
public class TextureNamingTests
{
    [Theory]
    [InlineData("faceDiffuseUrl", "face", "diffuse")]
    [InlineData("torsoSpecularUrl", "torso", "specular")]
    [InlineData("limbsGlossUrl", "limbs", "gloss")]
    [InlineData("genitalsNormalUrl", "genitals", "normal")]
    [InlineData("faceDecalUrl", "face", "decal")]
    [InlineData("torsoDetailUrl", "torso", "detail")]
    public void Slot_keys_split_into_zone_and_map_and_back(string key, string zone, string map)
    {
        Assert.True(TextureSlots.TryParseKey(key, out var z, out var m));
        Assert.Equal((zone, map), (z, m));
        Assert.Equal(key, TextureSlots.Key(zone, map));
    }

    [Theory]
    [InlineData("url")]
    [InlineData("faceUrl")]
    [InlineData("facediffuseUrl")]
    [InlineData("eyesDiffuseUrl")]
    [InlineData("customTexture_MainTex")]
    public void Other_keys_are_not_slots(string key)
    {
        Assert.False(TextureSlots.TryParseKey(key, out _, out _));
    }

    [Theory]
    [InlineData("FaceD.jpg", "face", "diffuse", true)]
    [InlineData("torsoN.png", "torso", "normal", true)]
    [InlineData("LimbsS.jpg", "limbs", "specular", true)]
    [InlineData("GenitalsG.jpg", "genitals", "gloss", true)]
    [InlineData("GenD.jpg", "genitals", "diffuse", true)]
    [InlineData("D_Limbs.jpg", "limbs", "diffuse", true)]
    [InlineData("Torso_N.png", "torso", "normal", true)]
    [InlineData("torsoNormal.png", "torso", "normal", true)]
    [InlineData("Sample_Face02_NORM2.png", "face", "normal", true)]
    [InlineData("SampleName2G_torso.jpg", "torso", "gloss", true)]
    [InlineData("limbs specular.jpg", "limbs", "specular", true)]
    [InlineData("Body_N.png", "torso", "normal", true)]
    [InlineData("Torso.png", "torso", "diffuse", false)]
    [InlineData("Sample 2_face - Copy.jpg", "face", "diffuse", false)]
    public void File_names_give_zone_and_map(string name, string zone, string map, bool named)
    {
        Assert.True(TextureFileNames.TryClassify(name, out var z, out var m, out var n));
        Assert.Equal((zone, map, named), (z, m, n));
    }

    [Theory]
    [InlineData("random.jpg")]
    [InlineData("Sample D.jpg")]
    [InlineData("Sample_eyes.jpg")]
    [InlineData("Makeup_face.png")]
    [InlineData("nails - limbs decal.png")]
    [InlineData("MouthD.jpg")]
    [InlineData("face_torso.jpg")]
    [InlineData("general.png")]
    [InlineData("Body_decal.png")]
    [InlineData("face decals.png")]
    [InlineData("Brows_face.png")]
    [InlineData("eyebrows face N.png")]
    [InlineData("Lashes_face.png")]
    [InlineData("lips face.png")]
    [InlineData("Nipples torso.png")]
    [InlineData("Bodysuit_D.png")]
    [InlineData("Body suit D.png")]
    [InlineData("torso clothing.png")]
    [InlineData("Body dress D.png")]
    [InlineData("latex body N.png")]
    public void Unclear_names_and_overlays_give_nothing(string name)
    {
        Assert.False(TextureFileNames.TryClassify(name, out _, out _, out _));
    }

    [Fact]
    public void A_folder_needs_two_skin_maps_to_be_a_set()
    {
        Assert.Empty(TextureSetCatalog.FolderMaps([("x/faceD.png", 8, 8)]));
        Assert.Empty(TextureSetCatalog.FolderMaps([("x/faceD.png", 8, 8), ("x/makeup face.png", 8, 8), ("x/random.png", 8, 8)]));
        Assert.Equal(2, TextureSetCatalog.FolderMaps([("x/faceD.png", 8, 8), ("x/faceN.png", 8, 8)]).Count);
        Assert.Equal(2, TextureSetCatalog.FolderMaps([("x/torsoN.png", 8, 8), ("x/limbsN.png", 8, 8)]).Count);
    }

    [Fact]
    public void A_folder_the_user_picked_by_hand_may_hold_one_map()
    {
        var one = Assert.Single(TextureSetCatalog.FolderMaps([("x/faceD.png", 8, 8), ("x/makeup face.png", 8, 8)], minMaps: 1));
        Assert.Equal(("face", "diffuse"), (one.Zone, one.Map));
    }
}
