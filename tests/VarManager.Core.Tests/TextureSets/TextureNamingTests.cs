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
    [InlineData("Body_decal.png", "torso", "decal", true)]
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
    public void Unclear_names_and_overlays_give_nothing(string name)
    {
        Assert.False(TextureFileNames.TryClassify(name, out _, out _, out _));
    }
}
