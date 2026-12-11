using System.Text.Json;
using VarManager.Core.Data;
using VarManager.Core.SkinPresets;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.Core.Tests.SkinPresets;

/// <summary>T13-1: slider ranges come from VaM presets saved at minimum and maximum, never from code.</summary>
public sealed class SkinSliderRangesTests
{
    [Fact]
    public void Ranges_come_from_the_minimum_and_maximum_presets()
    {
        var min = SkinPreset.Parse(SkinPresetTests.Synthetic(gloss: "0"));
        var max = SkinPreset.Parse(SkinPresetTests.Synthetic(gloss: "10"));
        max.SetSkinNumber(SkinPreset.SpecularFresnel, 1f);
        var defaults = SkinPreset.Parse(SkinPresetTests.Synthetic(gloss: "4.25"));

        var ranges = SkinSliderRanges.FromPresets(min, max, defaults);

        var gloss = Assert.Single(ranges, r => r.Storable == "skin" && r.Field == SkinPreset.Gloss);
        Assert.Equal((0f, 10f, 4.25f), (gloss.Min, gloss.Max, gloss.Default!.Value));
        var fresnel = Assert.Single(ranges, r => r.Storable == "skin" && r.Field == SkinPreset.SpecularFresnel);
        Assert.Equal((0.8f, 1f), (fresnel.Min, fresnel.Max));
        // A field with the same value in both presets wasn't moved, so it isn't a slider (teeth, renderQueue).
        Assert.DoesNotContain(ranges, r => r.Storable == "teeth" || r.Field is "renderQueue" or SkinPreset.SpecularIntensity);
        // Colours, choices, URLs and ids aren't sliders.
        Assert.DoesNotContain(ranges, r => r.Field is "Face" or "Skin Color" or "id" or "faceDiffuseUrl" or "hideMaterial");
    }

    [Fact]
    public void A_field_missing_from_the_maximum_preset_has_no_range_and_no_defaults_preset_means_no_defaults()
    {
        var min = SkinPreset.Parse(SkinPresetTests.Synthetic(gloss: "0"));
        var max = SkinPreset.Parse(SkinPresetTests.Synthetic(gloss: "10"));
        max.SetSkinNumber(SkinPreset.SpecularFresnel, 1f);
        max.RemoveField("skin", SkinPreset.Gloss);

        var ranges = SkinSliderRanges.FromPresets(min, max);

        Assert.DoesNotContain(ranges, r => r.Storable == "skin" && r.Field == SkinPreset.Gloss);
        Assert.Single(ranges, r => r.Field == SkinPreset.SpecularFresnel);
        Assert.All(ranges, r => Assert.Null(r.Default));
    }

    [Fact]
    public void Import_finds_the_samples_by_name_and_the_store_round_trips()
    {
        using var temp = new TempDirectory();
        var folder = temp.Combine("skin-presets");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Preset_AllMin.vap"), SkinPresetTests.Synthetic(gloss: "0"));
        File.WriteAllText(Path.Combine(folder, "Preset_AllMax.vap"), SkinPresetTests.Synthetic(gloss: "10"));
        File.WriteAllText(Path.Combine(folder, "Preset_Defaults.vap"), SkinPresetTests.Synthetic(gloss: "6.5"));

        var file = SkinSliderRanges.Import(folder);
        Assert.Equal(["Preset_AllMin.vap", "Preset_AllMax.vap", "Preset_Defaults.vap"], file.Sources);

        var store = new SkinSliderRangeStore(temp.Combine("VarManagerData"));
        store.Save(file);
        var loaded = store.Load();

        Assert.Equal(DataFileLoadStatus.Loaded, loaded.Status);
        Assert.Equal(SkinSliderRangeFile.CurrentSchemaVersion, loaded.Value.SchemaVersion);
        var gloss = SkinSliderRangeStore.Find(loaded.Value, "SKIN", SkinPreset.Gloss);
        Assert.NotNull(gloss);
        Assert.Equal((0f, 10f, 6.5f), (gloss.Min, gloss.Max, gloss.Default!.Value));
    }

    [Fact]
    public void Import_without_a_defaults_preset_takes_the_defaults_from_the_vam_default_profile()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(temp.Combine("Preset_Skin preset MIN.vap"), SkinPresetTests.Synthetic(gloss: "2"));
        File.WriteAllText(temp.Combine("Preset_Skin preset MAX.vap"), SkinPresetTests.Synthetic(gloss: "8"));

        var file = SkinSliderRanges.Import(temp.Path);

        var gloss = SkinSliderRangeStore.Find(file, "skin", SkinPreset.Gloss)!;
        Assert.Equal(SkinProfiles.VamDefault.Sliders[SkinPreset.Gloss], gloss.Default);
        Assert.Equal("profile: " + SkinProfiles.VamDefault.Name, file.Sources[^1]);
    }

    [Fact]
    public void Import_without_a_maximum_preset_says_so()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(temp.Combine("Preset_Min.vap"), SkinPresetTests.Synthetic());

        var error = Assert.Throws<InvalidDataException>(() => SkinSliderRanges.Import(temp.Path));
        Assert.Contains("\"max\"", error.Message);
    }

    [Theory]
    [InlineData("Skin presets")]
    [InlineData("skin-presets")]
    [InlineData("SKIN_PRESETS")]
    [InlineData("SkinPresets")]
    public void The_samples_folder_is_found_whatever_its_case_and_word_separator(string name)
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("Skin"));
        Directory.CreateDirectory(temp.Combine("skin presets old"));
        Directory.CreateDirectory(temp.Combine(name));

        Assert.Equal(temp.Combine(name), SkinSliderRanges.FindSamplesFolder(temp.Path));
    }

    [Fact]
    public void No_samples_folder_is_null()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine("skins"));

        Assert.Null(SkinSliderRanges.FindSamplesFolder(temp.Path));
        Assert.Null(SkinSliderRanges.FindSamplesFolder(temp.Combine("not there")));
    }

    [Fact]
    public void A_missing_ranges_file_loads_empty()
    {
        using var temp = new TempDirectory();
        var loaded = new SkinSliderRangeStore(temp.Path).Load();

        Assert.Equal(DataFileLoadStatus.Missing, loaded.Status);
        Assert.Empty(loaded.Value.Ranges);
    }

    [Fact]
    public void The_shipped_ranges_cover_every_skin_slider_with_a_default()
    {
        var file = SkinSliderRanges.BuiltIn;

        Assert.Equal(SkinSliderRangeFile.CurrentSchemaVersion, file.SchemaVersion);
        foreach (var field in SkinPreset.NumberFields)
        {
            var range = SkinSliderRangeStore.Find(file, SkinPreset.SkinStorable, field);
            Assert.NotNull(range);
            Assert.True(range.Min < range.Max, field);
            Assert.NotNull(range.Default);
        }
        // A fresh copy each time: changing one doesn't change the shipped data.
        file.Ranges.Clear();
        Assert.NotEmpty(SkinSliderRanges.BuiltIn.Ranges);
    }

    [Fact]
    public void Without_app_data_the_shipped_ranges_are_used_and_an_import_in_app_data_overrides_them()
    {
        using var temp = new TempDirectory();
        var store = new SkinSliderRangeStore(temp.Path);

        var (missing, missingIsBuiltIn) = store.LoadOrBuiltIn();
        Assert.True(missingIsBuiltIn);
        Assert.Equal(SkinSliderRanges.BuiltIn.Ranges.Count, missing.Ranges.Count);

        var own = new SkinSliderRangeFile { Ranges = [new SkinSliderRange { Storable = "skin", Field = SkinPreset.Gloss, Min = 0, Max = 20 }] };
        store.Save(own);
        var (stored, storedIsBuiltIn) = store.LoadOrBuiltIn();
        Assert.False(storedIsBuiltIn);
        Assert.Equal(20f, Assert.Single(stored.Ranges).Max);
    }

    [Fact]
    public void A_corrupt_ranges_file_never_throws_and_falls_back_to_the_shipped_ranges()
    {
        using var temp = new TempDirectory();
        var store = new SkinSliderRangeStore(temp.Path);
        File.WriteAllText(store.FilePath, "{ \"schemaVersion\": 1, \"ranges\": [ { not json");

        var (file, isBuiltIn) = store.LoadOrBuiltIn();

        Assert.True(isBuiltIn);
        Assert.NotEmpty(file.Ranges);
        // The unreadable file is kept aside, never deleted.
        Assert.NotEmpty(Directory.EnumerateFiles(temp.Path));
    }

    [Fact]
    public void Ranges_are_soft_a_value_outside_is_kept_and_written_unchanged()
    {
        var range = new SkinSliderRange { Storable = "skin", Field = SkinPreset.SpecularBumpiness, Min = 0, Max = 1 };
        Assert.False(range.Contains(1.464f));
        Assert.True(range.Contains(0.5f));
        Assert.Equal((0f, 1.464f), range.SpanFor(1.464f));
        Assert.Equal((-0.25f, 1f), range.SpanFor(-0.25f));
        Assert.Equal((0f, 1f), range.SpanFor(0.3f));

        var preset = SkinPreset.Parse(SkinPresetTests.Synthetic());
        preset.SetSkinNumber(SkinPreset.SpecularBumpiness, 1.464f);
        var reread = SkinPreset.Parse(preset.ToJson());
        Assert.Equal("1.464", reread.GetSkin(SkinPreset.SpecularBumpiness));
    }
}

/// <summary>T13-1 data for T13-4: the built-in slider profiles (Lexi, VaM's default, and Kayla).</summary>
public sealed class SkinProfilesTests
{
    // VaM's skin menu shows colours as 8-bit RGB; the profiles store VaM's h/s/v, which must show the same.
    public static TheoryData<string, string, int, int, int> ScreenshotColors => new()
    {
        { "lexi", SkinPreset.SkinColor, 255, 227, 227 },
        { "lexi", SkinPreset.SpecularColor, 225, 237, 255 },
        { "lexi", SkinPreset.SubsurfaceColor, 255, 191, 191 },
        { "kayla", SkinPreset.SkinColor, 255, 255, 255 },
        { "kayla", SkinPreset.SpecularColor, 255, 237, 227 },
        { "kayla", SkinPreset.SubsurfaceColor, 230, 205, 187 },
    };

    [Fact]
    public void Lexi_and_kayla_ship_with_every_slider_and_colour()
    {
        var profiles = SkinProfiles.BuiltIn;

        Assert.Equal(["lexi", "kayla"], profiles.Select(p => p.Id));
        Assert.Equal("Lexi (VaM default)", SkinProfiles.VamDefault.Name);
        foreach (var profile in profiles)
        {
            Assert.Equal(SkinPreset.NumberFields.OrderBy(f => f), profile.Sliders.Keys.OrderBy(f => f));
            Assert.Equal(SkinPreset.ColorFields.OrderBy(f => f), profile.Colors.Keys.OrderBy(f => f));
        }
        var kayla = SkinProfiles.Find(profiles, "KAYLA")!;
        Assert.Equal(6.132f, kayla.Sliders[SkinPreset.Gloss]);
        Assert.Equal(1.464f, kayla.Sliders[SkinPreset.SpecularBumpiness]);
    }

    [Theory]
    [MemberData(nameof(ScreenshotColors))]
    public void The_stored_hsv_shows_as_the_rgb_in_vams_skin_menu(string profileId, string field, int r, int g, int b)
    {
        var color = SkinProfiles.Find(SkinProfiles.BuiltIn, profileId)!.Colors[field];
        Assert.Equal((r, g, b), ToRgb(color));
    }

    [Fact]
    public void A_profile_writes_its_values_into_a_preset_unchanged_and_reads_back()
    {
        var kayla = SkinProfiles.Find(SkinProfiles.BuiltIn, "kayla")!;
        var preset = SkinPreset.Parse(SkinPresetTests.Synthetic());

        kayla.ApplyTo(preset);

        var reread = SkinPreset.Parse(preset.ToJson());
        Assert.Equal("1.464", reread.GetSkin(SkinPreset.SpecularBumpiness));
        Assert.Equal("6.132", reread.GetSkin(SkinPreset.Gloss));
        var back = SkinProfile.FromPreset(reread, "copy", "Copy");
        Assert.Equal(kayla.Sliders.OrderBy(p => p.Key), back.Sliders.OrderBy(p => p.Key));
        Assert.Equal(kayla.Colors.OrderBy(p => p.Key), back.Colors.OrderBy(p => p.Key));
    }

    [Fact]
    public void A_profile_file_reads_leniently_and_keeps_unknown_fields()
    {
        var file = SkinProfiles.Parse("""
            { // a comment
              "schemaVersion": 1,
              "profiles": [
                { "id": "mine", "name": "Mine", "sliders": { "Gloss": "7.5" }, "colors": { "Skin Color": { "h": 0.1, "s": 0.2, "v": 0.9 } }, "later": true },
                { "name": "no id" },
              ],
            }
            """);

        var mine = Assert.Single(file.Profiles);
        Assert.Equal(7.5f, mine.Sliders["Gloss"]);
        Assert.Equal(new HsvColor(0.1f, 0.2f, 0.9f), mine.Colors["Skin Color"]);
        Assert.Contains("later", JsonSerializer.Serialize(file, JsonDefaults.DataFile));
        Assert.Throws<InvalidDataException>(() => SkinProfiles.Parse("[ not a profile file"));
    }

    /// <summary>HSV to 8-bit RGB the usual way (Unity's <c>Color.HSVToRGB</c>), rounded.</summary>
    internal static (int R, int G, int B) ToRgb(HsvColor color)
    {
        double h = color.H * 6, s = color.S, v = color.V;
        var sector = (int)Math.Floor(h) % 6;
        var f = h - Math.Floor(h);
        double p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        var (r, g, b) = sector switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        return ((int)Math.Round(r * 255), (int)Math.Round(g * 255), (int)Math.Round(b * 255));
    }
}

/// <summary>
/// The real sample presets (samples\Skin presets\ or samples\skin-presets\, git-ignored; VM_SAMPLES in a
/// worktree): T13-1's "ranges loaded from the samples". Skipped cleanly without them.
/// </summary>
public sealed class SkinSliderRangesSampleTests(ITestOutputHelper output)
{
    internal static string? Folder
    {
        get
        {
            string? root = Environment.GetEnvironmentVariable("VM_SAMPLES") is { Length: > 0 } configured ? configured : null;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); root is null && dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                    root = Path.Combine(dir.FullName, "samples");
            return root is null ? null : SkinSliderRanges.FindSamplesFolder(root);
        }
    }

    [SkinPresetSamplesFact]
    public void The_sample_presets_give_ranges_for_the_skin_sliders()
    {
        var file = SkinSliderRanges.Import(Folder!);
        foreach (var range in file.Ranges)
            output.WriteLine($"{range.Storable} / {range.Field}: {range.Min} .. {range.Max}, default {range.Default?.ToString() ?? "none"}");

        // Every skin slider, and nothing else: teeth, tongue and mouth weren't moved in the samples.
        Assert.Equal(SkinPreset.NumberFields.OrderBy(f => f), file.Ranges.Select(r => r.Field).OrderBy(f => f));
        Assert.All(file.Ranges, r => Assert.Equal(SkinPreset.SkinStorable, r.Storable));
        Assert.All(file.Ranges, r => Assert.True(r.Min < r.Max, $"{r.Field}: minimum and maximum are the same"));
        Assert.All(file.Ranges, r => Assert.NotNull(r.Default));
    }

    [SkinPresetSamplesFact]
    public void The_shipped_ranges_are_what_the_samples_give()
    {
        var imported = SkinSliderRanges.Import(Folder!);
        var shipped = SkinSliderRanges.BuiltIn;

        Assert.Equal(imported.Sources, shipped.Sources);
        Assert.Equal(Describe(imported), Describe(shipped));

        static List<string> Describe(SkinSliderRangeFile file) =>
            file.Ranges.Select(r => $"{r.Storable}|{r.Field}|{r.Min:R}|{r.Max:R}|{r.Default:R}").ToList();
    }

    [SkinPresetSamplesFact]
    public void The_samples_were_saved_with_vams_default_colours()
    {
        // The minimum and maximum presets were saved on a new Person atom: their colours are VaM's defaults,
        // the colours the "Lexi (VaM default)" profile carries.
        var (min, max, _) = SkinSliderRanges.FindSamples(Folder!);
        var lexi = SkinProfiles.VamDefault;
        foreach (var path in new[] { min, max })
        {
            var preset = SkinPreset.Load(path);
            foreach (var field in SkinPreset.ColorFields)
                Assert.Equal(lexi.Colors[field], preset.GetSkinColor(field));
        }
    }

    internal sealed class SkinPresetSamplesFactAttribute : FactAttribute
    {
        public SkinPresetSamplesFactAttribute()
        {
            if (Folder is null)
                Skip = "samples/Skin presets (or skin-presets) not found; set VM_SAMPLES to point at samples/.";
        }
    }
}

/// <summary>
/// Compares the built-in profiles with VaM's REN presets in the user's test install (VM_VAM_ROOT, read-only).
/// The REN presets share one material block (only their texture URLs differ), so they aren't the skin menu's
/// defaults; Kayla's colours do match its REN preset. Differences are written to the output, not failed.
/// </summary>
public sealed class SkinProfileInstallTests(ITestOutputHelper output)
{
    [VamRootFact]
    public void The_profiles_compared_with_the_ren_presets()
    {
        var folder = Path.Combine(VamRootFactAttribute.Root!, "Custom", "Atom", "Person", "Skin");
        foreach (var (id, file) in new[] { ("lexi", "Preset_REN_Lexi.vap"), ("kayla", "Preset_REN_Kayla.vap") })
        {
            var path = Path.Combine(folder, file);
            if (!File.Exists(path))
            {
                output.WriteLine($"{file}: not in the install");
                continue;
            }
            var profile = SkinProfiles.Find(SkinProfiles.BuiltIn, id)!;
            var preset = SkinPreset.Load(path);
            foreach (var (field, value) in profile.Sliders)
            {
                var inPreset = preset.GetSkinNumber(field);
                output.WriteLine($"{profile.Name} / {field}: profile {value}, preset {inPreset?.ToString() ?? "none"}{(inPreset == value ? "" : "  DIFFERENT")}");
            }
            foreach (var (field, color) in profile.Colors)
            {
                var inPreset = preset.GetSkinColor(field);
                var shown = inPreset is { } c ? SkinProfilesTests.ToRgb(c).ToString() : "none";
                output.WriteLine($"{profile.Name} / {field}: profile {SkinProfilesTests.ToRgb(color)}, preset {shown}{(inPreset == color ? "" : "  DIFFERENT")}");
            }
            if (id == "kayla")
                foreach (var (field, color) in profile.Colors)
                    Assert.Equal(color, preset.GetSkinColor(field));
        }
    }
}
