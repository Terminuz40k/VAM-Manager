using System.Text;
using VarManager.Core.SkinPresets;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.Core.Tests.SkinPresets;

/// <summary>T13-1: the skin preset model reads, edits and writes VaM's skin presets without losing anything.</summary>
public sealed class SkinPresetTests
{
    /// <summary>A synthetic skin preset laid out the way VaM writes one (LF lines, ", " before each break, no final newline).</summary>
    internal static string Synthetic(string character = "Female 1", string skinId = "skin", string gloss = "6") => string.Join("\n",
        "{ ",
        "   \"setUnlistedParamsToDefault\" : \"true\", ",
        "   \"storables\" : [ ",
        "      { ",
        "         \"id\" : \"geometry\", ",
        $"         \"character\" : \"{character}\"",
        "      }, ",
        "      { ",
        $"         \"id\" : \"{skinId}\", ",
        "         \"hideMaterial\" : \"false\", ",
        "         \"renderQueue\" : \"1999\", ",
        "         \"Specular Intensity\" : \"1\", ",
        $"         \"Gloss\" : \"{gloss}\", ",
        "         \"Specular Fresnel\" : \"0.8\", ",
        "         \"Diffuse Bumpiness\" : \"0.1\", ",
        "         \"Face\" : \"No Makeup\", ",
        "         \"Skin Color\" : { ",
        "            \"h\" : \"0\", ",
        "            \"s\" : \"0\", ",
        "            \"v\" : \"1\"",
        "         }, ",
        "         \"Specular Color\" : { ",
        "            \"h\" : \"0.06201547\", ",
        "            \"s\" : \"0.1102941\", ",
        "            \"v\" : \"1\"",
        "         }",
        "      }, ",
        "      { ",
        "         \"id\" : \"textures\", ",
        "         \"autoBlendGenitalTextures\" : \"false\", ",
        "         \"autoBlendGenitalSpecGlossNormalTextures\" : \"true\", ",
        "         \"autoBlendGenitalLightenDarken\" : \"0\", ",
        "         \"autoBlendGenitalHueOffset\" : \"0.05\", ",
        "         \"autoBlendGenitalSaturationOffset\" : \"-0.1\", ",
        "         \"faceDiffuseUrl\" : \"Alice.SkinSet.3:/Custom/Atom/Person/Textures/Alice/face_D.jpg\", ",
        "         \"torsoDiffuseUrl\" : \"Custom/Atom/Person/Textures/Local/torso_D.png\", ",
        "         \"limbsDiffuseUrl\" : \"\", ",
        "         \"genitalsNormalUrl\" : \"Alice.SkinSet.latest:/Custom/Atom/Person/Textures/Alice/gen_N.png\"",
        "      }, ",
        "      { ",
        "         \"id\" : \"teeth\", ",
        "         \"Gloss\" : \"7\", ",
        "         \"customTexture_MainTex\" : \"\", ",
        "         \"Diffuse Color\" : { ",
        "            \"h\" : \"0.1074074\", ",
        "            \"s\" : \"0.01764709\", ",
        "            \"v\" : \"1\"",
        "         }",
        "      }",
        "   ]",
        "}");

    [Fact]
    public void An_unchanged_preset_writes_back_byte_identical()
    {
        var text = Synthetic();
        var bytes = Encoding.UTF8.GetBytes(text);
        var preset = SkinPreset.Parse(bytes);

        Assert.Equal(bytes, preset.ToBytes());
        Assert.Equal(text, preset.ToJson());
        // The parse kept every token: writing the tree fresh in VaM's format gives the same text.
        Assert.Equal(text, preset.Document.Rewrite());
    }

    [Fact]
    public void Bom_crlf_comments_and_trailing_commas_are_read_and_kept()
    {
        var text = "﻿{ \r\n  // a comment\r\n  \"setUnlistedParamsToDefault\" : \"true\",\r\n  \"storables\" : [ { \"id\" : \"geometry\", \"character\" : \"Female 2\", /* note */ }, ],\r\n}\r\n";
        var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(text[1..])).ToArray();

        var preset = SkinPreset.Parse(bytes);

        Assert.Equal("Female 2", preset.Character);
        Assert.True(preset.SetUnlistedParamsToDefault);
        Assert.Equal(bytes, preset.ToBytes());
    }

    [Fact]
    public void Typed_fields_read_as_VaM_wrote_them()
    {
        var preset = SkinPreset.Parse(Synthetic());

        Assert.Equal("Female 1", preset.Character);
        Assert.True(preset.SetUnlistedParamsToDefault);
        Assert.Equal("skin", preset.SkinStorableId);
        Assert.Equal(6f, preset.GetSkinNumber(SkinPreset.Gloss));
        Assert.Equal(0.8f, preset.GetSkinNumber(SkinPreset.SpecularFresnel));
        Assert.Null(preset.GetSkinNumber(SkinPreset.GlobalIlluminationFilter));
        Assert.Equal(new HsvColor(0, 0, 1), preset.GetSkinColor(SkinPreset.SkinColor));
        Assert.Equal(new HsvColor(0.06201547f, 0.1102941f, 1), preset.GetSkinColor(SkinPreset.SpecularColor));
        Assert.Null(preset.GetSkinColor(SkinPreset.SubsurfaceColor));
        Assert.Equal("No Makeup", preset.Face);
        Assert.Null(preset.Nails);
        Assert.Equal("Alice.SkinSet.3:/Custom/Atom/Person/Textures/Alice/face_D.jpg", preset.GetTextureUrl(SkinRegion.Face, SkinMap.Diffuse));
        Assert.Equal("", preset.GetTextureUrl(SkinRegion.Limbs, SkinMap.Diffuse));
        Assert.Null(preset.GetTextureUrl(SkinRegion.Face, SkinMap.Decal));
        Assert.Equal("Alice.SkinSet.latest:/Custom/Atom/Person/Textures/Alice/gen_N.png", preset.GetTextureUrl(SkinRegion.Genitals, SkinMap.Normal));
        Assert.False(preset.AutoBlendGenitalTextures);
        Assert.True(preset.AutoBlendGenitalSpecGlossNormalTextures);
        Assert.Equal(0f, preset.AutoBlendGenitalLightenDarken);
        Assert.Equal(0.05f, preset.AutoBlendGenitalHueOffset);
        Assert.Equal(-0.1f, preset.AutoBlendGenitalSaturationOffset);
        Assert.Equal(["geometry", "skin", "textures", "teeth"], preset.StorableIds);
    }

    [Theory]
    [InlineData(SkinRegion.Face, SkinMap.Diffuse, "faceDiffuseUrl")]
    [InlineData(SkinRegion.Torso, SkinMap.Specular, "torsoSpecularUrl")]
    [InlineData(SkinRegion.Limbs, SkinMap.Gloss, "limbsGlossUrl")]
    [InlineData(SkinRegion.Genitals, SkinMap.Normal, "genitalsNormalUrl")]
    [InlineData(SkinRegion.Face, SkinMap.Detail, "faceDetailUrl")]
    [InlineData(SkinRegion.Genitals, SkinMap.Decal, "genitalsDecalUrl")]
    public void Texture_keys_are_VaMs_names(SkinRegion region, SkinMap map, string key) =>
        Assert.Equal(key, SkinPreset.TextureKey(region, map));

    [Fact]
    public void Editing_one_field_changes_only_that_value()
    {
        var text = Synthetic();
        var preset = SkinPreset.Parse(text);

        preset.SetSkinNumber(SkinPreset.Gloss, 4.25f);

        Assert.Equal(text.Replace("\"Gloss\" : \"6\"", "\"Gloss\" : \"4.25\""), preset.ToJson());
        Assert.Equal("7", preset.GetField("teeth", SkinPreset.Gloss));
    }

    [Fact]
    public void Editing_a_colour_changes_only_its_hsv_values()
    {
        var text = Synthetic();
        var preset = SkinPreset.Parse(text);

        preset.SetSkinColor(SkinPreset.SkinColor, new HsvColor(0.1f, 0.25f, 0.9f));

        var expected = text.Replace(
            "\"Skin Color\" : { \n            \"h\" : \"0\", \n            \"s\" : \"0\", \n            \"v\" : \"1\"",
            "\"Skin Color\" : { \n            \"h\" : \"0.1\", \n            \"s\" : \"0.25\", \n            \"v\" : \"0.9\"");
        Assert.NotEqual(text, expected);
        Assert.Equal(expected, preset.ToJson());
    }

    [Fact]
    public void Editing_a_url_keeps_every_other_line()
    {
        var text = Synthetic();
        var preset = SkinPreset.Parse(text);

        preset.SetTextureUrl(SkinRegion.Limbs, SkinMap.Diffuse, "Custom/Atom/Person/Textures/VarManager/Me/Look/limbs_D_ab12.png");
        preset.SetTextureUrl(SkinRegion.Face, SkinMap.Diffuse, "");

        var expected = text
            .Replace("\"limbsDiffuseUrl\" : \"\"", "\"limbsDiffuseUrl\" : \"Custom/Atom/Person/Textures/VarManager/Me/Look/limbs_D_ab12.png\"")
            .Replace("\"faceDiffuseUrl\" : \"Alice.SkinSet.3:/Custom/Atom/Person/Textures/Alice/face_D.jpg\"", "\"faceDiffuseUrl\" : \"\"");
        Assert.Equal(expected, preset.ToJson());
    }

    [Fact]
    public void A_missing_field_is_added_after_the_last_one_in_VaMs_format()
    {
        var text = Synthetic();
        var preset = SkinPreset.Parse(text);

        preset.SetTextureUrl(SkinRegion.Face, SkinMap.Decal, "a/b.png");
        preset.Nails = "Natural";
        preset.SetSkinColor(SkinPreset.SubsurfaceColor, new HsvColor(0.5f, 0.2f, 1f));

        var json = preset.ToJson();
        Assert.Contains("gen_N.png\", \n         \"faceDecalUrl\" : \"a/b.png\"\n      }, ", json);
        Assert.Contains(
            "         }, \n         \"Nails\" : \"Natural\", \n         \"Subsurface Color\" : { \n            \"h\" : \"0.5\", \n            \"s\" : \"0.2\", \n            \"v\" : \"1\"\n         }\n      }, ",
            json);
        // A fresh VaM-format write of the edited tree is the edited text: the additions match VaM's layout.
        Assert.Equal(json, preset.Document.Rewrite());
        Assert.Equal("Natural", SkinPreset.Parse(json).Nails);
    }

    [Fact]
    public void Removing_and_setting_back_restores_the_text()
    {
        var text = Synthetic();
        var preset = SkinPreset.Parse(text);

        preset.Face = null;
        Assert.DoesNotContain("\"Face\"", preset.ToJson());
        Assert.Null(preset.Face);
        Assert.Equal(preset.ToJson(), preset.Document.Rewrite());

        preset.AutoBlendGenitalTextures = null;
        preset.AutoBlendGenitalTextures = true;
        Assert.True(preset.AutoBlendGenitalTextures);
        Assert.Equal(preset.ToJson(), preset.Document.Rewrite());
    }

    [Fact]
    public void A_skin_storable_named_after_the_character_is_found_by_its_colour()
    {
        var preset = SkinPreset.Parse(Synthetic(character: "Female Dummy", skinId: "femaledummy"));

        Assert.Equal("femaledummy", preset.SkinStorableId);
        Assert.Equal(6f, preset.GetSkinNumber(SkinPreset.Gloss));

        preset.SetSkinNumber(SkinPreset.Gloss, 3f);
        Assert.Equal(3f, preset.GetSkinNumber(SkinPreset.Gloss));
        Assert.DoesNotContain("\"id\" : \"skin\"", preset.ToJson());
    }

    [Fact]
    public void Missing_storables_are_added()
    {
        var preset = SkinPreset.Parse("{ \"setUnlistedParamsToDefault\" : \"true\" }");

        preset.Character = "Female 3";
        preset.SetSkinNumber(SkinPreset.Gloss, 5f);
        preset.SetTextureUrl(SkinRegion.Torso, SkinMap.Diffuse, "x.png");

        var reread = SkinPreset.Parse(preset.ToJson());
        Assert.Equal("Female 3", reread.Character);
        Assert.Equal(5f, reread.GetSkinNumber(SkinPreset.Gloss));
        Assert.Equal("x.png", reread.GetTextureUrl(SkinRegion.Torso, SkinMap.Diffuse));
        Assert.Equal(["geometry", "skin", "textures"], reread.StorableIds);
    }

    [Fact]
    public void Create_writes_a_preset_in_VaMs_format()
    {
        var preset = SkinPreset.Create("Female 1");
        preset.SetSkinNumber(SkinPreset.Gloss, 4.25f);
        preset.SetTextureUrl(SkinRegion.Face, SkinMap.Diffuse, "f.png");

        var json = preset.ToJson();
        Assert.StartsWith("{ \n   \"setUnlistedParamsToDefault\" : \"true\", \n   \"storables\" : [ \n      { \n         \"id\" : \"geometry\", ", json);
        Assert.Contains("      { \n         \"id\" : \"skin\", \n         \"Gloss\" : \"4.25\"\n      }, ", json);
        Assert.Equal(json, preset.Document.Rewrite());
        Assert.DoesNotContain("\r", json);
        Assert.False(preset.Document.HasBom);
    }

    [Fact]
    public void Bare_tokens_stay_as_written_and_read_as_values()
    {
        var text = "{ \"storables\" : [ { \"id\" : \"skin\", \"Gloss\" : 4.50, \"Skin Color\" : { \"h\" : 0, \"s\" : 0, \"v\" : 1 } } ], \"setUnlistedParamsToDefault\" : true }";
        var preset = SkinPreset.Parse(text);

        Assert.Equal(text, preset.ToJson());
        Assert.Equal(4.5f, preset.GetSkinNumber(SkinPreset.Gloss));
        Assert.True(preset.SetUnlistedParamsToDefault);
        Assert.Equal(new HsvColor(0, 0, 1), preset.GetSkinColor(SkinPreset.SkinColor));
    }

    [Fact]
    public void Escapes_are_decoded_and_written_back()
    {
        var preset = SkinPreset.Parse(Synthetic());
        preset.Face = "Say \"hi\"\\ é";

        Assert.Contains("\"Face\" : \"Say \\\"hi\\\"\\\\ é\"", preset.ToJson());
        Assert.Equal("Say \"hi\"\\ é", SkinPreset.Parse(preset.ToJson()).Face);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[ ]")]
    [InlineData("{ \"a\" : ")]
    [InlineData("{ \"a\" \"b\" }")]
    public void Broken_text_throws_a_format_error(string text) =>
        Assert.Throws<FormatException>(() => SkinPreset.Parse(text));

    [Fact]
    public void Reads_from_a_file_and_from_inside_a_package()
    {
        using var temp = new TempDirectory();
        var file = temp.Combine("loose.vap");
        File.WriteAllText(file, Synthetic(gloss: "2"));
        var packages = temp.Combine("AddonPackages");
        Directory.CreateDirectory(packages);
        var var = new VarBuilder("Alice", "SkinSet", 3)
            .AddFile("Custom/Atom/Person/Skin/Alice/Preset_Test.vap", Synthetic(gloss: "3"))
            .Build(packages);

        Assert.Equal(2f, SkinPreset.Load(file).GetSkinNumber(SkinPreset.Gloss));
        Assert.Equal(3f, SkinPreset.Load(var + ":/Custom/Atom/Person/Skin/Alice/Preset_Test.vap").GetSkinNumber(SkinPreset.Gloss));
        var byReference = SkinPreset.Load("Alice.SkinSet.latest:/Custom/Atom/Person/Skin/Alice/Preset_Test.vap", packages);
        Assert.Equal(Synthetic(gloss: "3"), byReference.ToJson());
    }

    [Fact]
    public void Save_writes_the_bytes()
    {
        using var temp = new TempDirectory();
        var preset = SkinPreset.Parse(Synthetic());
        preset.Character = "Female 2";
        var path = temp.Combine("out", "Preset_New.vap");

        preset.Save(path);

        Assert.Equal(preset.ToBytes(), File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".tmp"));
    }
}

/// <summary>
/// T13-1 acceptance: every skin preset in a VaM install round-trips losslessly. The VaM folder is read-only
/// and comes from <c>VM_VAM_ROOT</c>; without it the test is skipped. Output gives counts and numbers only,
/// never preset names.
/// </summary>
public sealed class SkinPresetInstallTests(ITestOutputHelper output)
{
    [VamRootFact]
    public void Every_skin_preset_in_the_install_round_trips_byte_identical()
    {
        var folder = Path.Combine(VamRootFactAttribute.Root!, "Custom", "Atom", "Person", "Skin");
        var files = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.vap", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        Assert.NotEmpty(files);

        var failures = new List<string>();
        for (var i = 0; i < files.Count; i++)
        {
            var bytes = File.ReadAllBytes(files[i]);
            var preset = SkinPreset.Parse(bytes);
            var sameBytes = preset.ToBytes().AsSpan().SequenceEqual(bytes);
            var sameRewrite = preset.Document.Rewrite() == preset.Document.Text;

            // Touch every typed field: reading must not change anything either.
            _ = (preset.Character, preset.SkinStorableId, preset.Face, preset.Nails, preset.AutoBlendGenitalTextures);
            foreach (var field in SkinPreset.NumberFields)
                _ = preset.GetSkinNumber(field);
            foreach (var field in SkinPreset.ColorFields)
                _ = preset.GetSkinColor(field);
            foreach (var region in Enum.GetValues<SkinRegion>())
                foreach (var map in Enum.GetValues<SkinMap>())
                    _ = preset.GetTextureUrl(region, map);
            var afterReads = preset.ToBytes().AsSpan().SequenceEqual(bytes);

            // An edit and its undo give the original bytes back.
            var gloss = preset.GetSkin(SkinPreset.Gloss);
            var undone = true;
            if (gloss is not null)
            {
                preset.SetSkin(SkinPreset.Gloss, "1.5");
                preset.SetSkin(SkinPreset.Gloss, gloss);
                undone = preset.ToBytes().AsSpan().SequenceEqual(bytes);
            }

            output.WriteLine($"Preset {i + 1}: {bytes.Length} bytes, {preset.StorableIds.Count} storables, " +
                             $"bytes {(sameBytes ? "identical" : "DIFFER")}, VaM-format rewrite {(sameRewrite ? "identical" : "differs")}, " +
                             $"after reads {(afterReads ? "identical" : "DIFFER")}, edit+undo {(undone ? "identical" : "DIFFER")}");
            if (!sameBytes || !afterReads || !undone)
                failures.Add($"Preset {i + 1}");
        }
        output.WriteLine($"{files.Count} presets, {files.Count - failures.Count} lossless.");
        Assert.True(failures.Count == 0, string.Join(", ", failures));
    }
}

/// <summary>A fact that needs a VaM install, named by VM_VAM_ROOT (read-only): skipped when it isn't set or doesn't exist.</summary>
internal sealed class VamRootFactAttribute : FactAttribute
{
    public static string? Root =>
        Environment.GetEnvironmentVariable("VM_VAM_ROOT") is { Length: > 0 } root && Directory.Exists(root) ? root : null;

    public VamRootFactAttribute()
    {
        if (Root is null)
            Skip = "No VaM install (set VM_VAM_ROOT to a VaM folder to round-trip its skin presets).";
    }
}
