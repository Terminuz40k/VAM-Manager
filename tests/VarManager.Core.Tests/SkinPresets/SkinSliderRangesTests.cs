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
        // Other storables' numbers are kept, keyed by storable.
        Assert.Single(ranges, r => r.Storable == "teeth" && r.Field == SkinPreset.Gloss);
        // Colours, choices, URLs and ids aren't sliders.
        Assert.DoesNotContain(ranges, r => r.Field is "Face" or "Skin Color" or "id" or "faceDiffuseUrl" or "hideMaterial");
    }

    [Fact]
    public void A_field_missing_from_the_maximum_preset_has_no_range_and_no_defaults_preset_means_no_defaults()
    {
        var min = SkinPreset.Parse(SkinPresetTests.Synthetic());
        var max = SkinPreset.Parse(SkinPresetTests.Synthetic());
        max.RemoveField("skin", SkinPreset.Gloss);

        var ranges = SkinSliderRanges.FromPresets(min, max);

        Assert.DoesNotContain(ranges, r => r.Storable == "skin" && r.Field == SkinPreset.Gloss);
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
        File.WriteAllText(Path.Combine(folder, "Preset_Defaults.vap"), SkinPresetTests.Synthetic(gloss: "6"));

        var file = SkinSliderRanges.Import(folder);
        Assert.Equal(["Preset_AllMin.vap", "Preset_AllMax.vap", "Preset_Defaults.vap"], file.Sources);

        var store = new SkinSliderRangeStore(temp.Combine("VarManagerData"));
        store.Save(file);
        var loaded = store.Load();

        Assert.Equal(DataFileLoadStatus.Loaded, loaded.Status);
        Assert.Equal(SkinSliderRangeFile.CurrentSchemaVersion, loaded.Value.SchemaVersion);
        var gloss = SkinSliderRangeStore.Find(loaded.Value, "SKIN", SkinPreset.Gloss);
        Assert.NotNull(gloss);
        Assert.Equal((0f, 10f, 6f), (gloss.Min, gloss.Max, gloss.Default!.Value));
    }

    [Fact]
    public void Import_without_a_maximum_preset_says_so()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(temp.Combine("Preset_Min.vap"), SkinPresetTests.Synthetic());

        var error = Assert.Throws<InvalidDataException>(() => SkinSliderRanges.Import(temp.Path));
        Assert.Contains("\"max\"", error.Message);
    }

    [Fact]
    public void A_missing_ranges_file_loads_empty()
    {
        using var temp = new TempDirectory();
        var loaded = new SkinSliderRangeStore(temp.Path).Load();

        Assert.Equal(DataFileLoadStatus.Missing, loaded.Status);
        Assert.Empty(loaded.Value.Ranges);
    }
}

/// <summary>
/// The real sample presets (samples\skin-presets\, git-ignored; VM_SAMPLES in a worktree). Skipped until the
/// user adds them: T13-1's "ranges loaded from the samples" is blocked on this.
/// </summary>
public sealed class SkinSliderRangesSampleTests(ITestOutputHelper output)
{
    private static string? Folder
    {
        get
        {
            string? root = Environment.GetEnvironmentVariable("VM_SAMPLES") is { Length: > 0 } configured ? configured : null;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); root is null && dir is not null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                    root = Path.Combine(dir.FullName, "samples");
            var folder = root is null ? null : Path.Combine(root, "skin-presets");
            return folder is not null && Directory.Exists(folder) ? folder : null;
        }
    }

    [SkinPresetSamplesFact]
    public void The_sample_presets_give_ranges_for_the_skin_sliders()
    {
        var file = SkinSliderRanges.Import(Folder!);
        var skin = file.Ranges.Where(r => SkinPreset.NumberFields.Contains(r.Field)).ToList();
        foreach (var range in file.Ranges)
            output.WriteLine($"{range.Storable} / {range.Field}: {range.Min} .. {range.Max}, default {range.Default?.ToString() ?? "none"}");
        Assert.NotEmpty(skin);
        Assert.All(skin, r => Assert.True(r.Min < r.Max, $"{r.Field}: minimum and maximum are the same"));
    }

    internal sealed class SkinPresetSamplesFactAttribute : FactAttribute
    {
        public SkinPresetSamplesFactAttribute()
        {
            if (Folder is null)
                Skip = "samples/skin-presets not found (blocked on samples; set VM_SAMPLES to point at samples/).";
        }
    }
}
