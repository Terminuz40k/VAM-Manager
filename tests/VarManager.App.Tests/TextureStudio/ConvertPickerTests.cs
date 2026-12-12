using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Converter;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T11-10: the Convert tab where several images fit one map: a picker in Sources with the files and
/// "Convert all"; a pick goes into the job as that map's input, Convert all as the job's variants;
/// the last choice comes back for the same files. Synthetic DAZ library and procedural skins only.
/// </summary>
public class ConvertPickerTests : IDisposable
{
    private readonly StudioFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    /// <summary>The synthetic V4 skin with a second image for <paramref name="map"/> ("FACE", "TORSO"): two make-up variants (no type word in the names).</summary>
    private string TwoImagesFor(string map, string name = "V4 Skin")
    {
        var folder = SyntheticDaz.WriteSkin(_fixture.Combine("skins", name));
        File.Move(Path.Combine(folder, $"skin_{map}.png"), Path.Combine(folder, $"skin_{map}_Pale.png"));
        File.WriteAllBytes(Path.Combine(folder, $"skin_{map}_Tan.png"), StudioFixture.Skin(64, 0.6f, 0.4f, 0.3f, 9));
        return folder;
    }

    private ConvertTabViewModel Convert(string folder)
    {
        var studio = _fixture.Studio;
        studio.SelectedTab = studio.Convert;
        studio.Convert.SelectRoute("v4");
        studio.Convert.Resolution = 2048;
        studio.Convert.SourceFolder = folder;
        return studio.Convert;
    }

    private static StudioSourceRow PickerRow(ConvertTabViewModel view) => Assert.Single(view.Sources, s => s.Picker is not null);

    private static void Pick(ConvertTabViewModel view, string value) =>
        PickerRow(view).Picker!.Selected = PickerRow(view).Picker!.Items.Single(i => i.Value == value || i.File is { } f && Path.GetFileName(f) == value);

    [Fact]
    public void Two_face_images_block_until_one_is_picked_and_the_picked_one_converts()
    {
        var view = Convert(TwoImagesFor("FACE"));

        Assert.False(view.CanBuild);
        Assert.Contains("2 files could be the diffuse face map", view.ProblemsText);
        var row = PickerRow(view);
        Assert.Equal("face diffuse", row.Role);
        Assert.True(row.IsMissing);
        Assert.Null(row.Picker!.Selected);
        Assert.Equal(["skin_FACE_Pale.png", "skin_FACE_Tan.png", "Convert all (2)"], row.Picker.Items.Select(i => i.Label));
        Assert.Equal(ConvertVariants.All, row.Picker.Items[^1].Value);

        Pick(view, "skin_FACE_Tan.png");

        Assert.True(view.CanBuild, view.ProblemsText);
        var job = JobFile.Parse(view.JobJson);
        Assert.Contains(job.Inputs, i => i.EndsWith("skin_FACE_Tan.png", StringComparison.Ordinal));
        Assert.DoesNotContain(job.Inputs, i => i.EndsWith("skin_FACE_Pale.png", StringComparison.Ordinal));
        Assert.False(job.Parameters.ContainsKey("variants"));
        Assert.Equal("skin_FACE_Tan.png", PickerRow(view).Picker!.Selected!.Label); // the picker stays, showing the pick

        var result = JobRunner.Run(job, _fixture.Data);
        Assert.Contains(result.Files, f => Path.GetFileName(f.Path).StartsWith("skin_FACE_Tan_", StringComparison.Ordinal));
    }

    [Fact]
    public void Convert_all_runs_once_per_image_into_sets_of_their_own()
    {
        var view = Convert(TwoImagesFor("FACE"));

        Pick(view, ConvertVariants.All);

        Assert.True(view.CanBuild, view.ProblemsText);
        Assert.Contains(view.Sources, s => s.Role == "Output sets" && s.Value.Contains("V4 Skin_Pale, V4 Skin_Tan", StringComparison.Ordinal));
        var job = JobFile.Parse(view.JobJson);
        Assert.Equal(",,Pale,Tan", job.Parameters["variants"]!.GetValue<string>());
        Assert.Equal(4, job.Inputs.Count);
        JobRunner.Check(job, _fixture.Data);

        var written = JobRunner.Run(job, _fixture.Data).Files.Select(f => f.Path).ToList();
        // One file per image, under its own name; the torso and limbs both sets share are there once.
        foreach (var file in new[] { "skin_FACE_Pale", "skin_FACE_Tan", "skin_TORSO", "skin_LIMBS" })
            Assert.Single(written, f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), $"^{file}_[0-9a-f]{{6}}\\.png$"));
        // Each set is still complete: the run's record lists every map of both.
        var sets = ConvertRecord.ReadAll(written).Single().Record.Sets;
        Assert.Equal(["V4 Skin_Pale", "V4 Skin_Tan"], sets.Select(s => s.Name));
        Assert.All(sets, s => Assert.Equal(["face", "torso", "limbs"], s.Maps.Select(m => m.Tile)));
    }

    [Fact]
    public void A_picker_appears_for_a_slot_other_than_the_face_too()
    {
        var view = Convert(TwoImagesFor("TORSO"));

        Assert.False(view.CanBuild);
        var row = PickerRow(view);
        Assert.Equal("torso diffuse", row.Role);
        Assert.Equal(3, row.Picker!.Items.Count);

        Pick(view, "skin_TORSO_Pale.png");
        Assert.True(view.CanBuild, view.ProblemsText);
    }

    [Fact]
    public void A_folder_with_only_a_face_image_converts_the_face_tile_alone()
    {
        var folder = _fixture.Combine("skins", "Face Only");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "skin_FACE.png"), StudioFixture.Skin(64, 0.8f, 0.6f, 0.5f, 1));
        var view = Convert(folder);

        Assert.True(view.CanBuild, view.ProblemsText);
        Assert.Contains(view.Sources, s => s.Role == "Note" && s.Value == "No torso image: the torso map won't be converted.");
        Assert.Contains(view.Sources, s => s.Role == "Tiles" && s.Value.StartsWith("Converts face; not torso", StringComparison.Ordinal));
        Assert.DoesNotContain(view.Sources, s => s.IsMissing);

        var names = JobRunner.Run(JobFile.Parse(view.JobJson), _fixture.Data).Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("skin_FACE_", StringComparison.Ordinal));
        Assert.DoesNotContain(names, n => n.Contains("torso", StringComparison.OrdinalIgnoreCase) || n.Contains("limbs", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Convert_all_on_a_specular_map_only_the_face_has_is_left_out_with_a_note_and_runs()
    {
        var folder = SyntheticDaz.WriteSkin(_fixture.Combine("skins", "Spec Skin"));
        File.WriteAllBytes(Path.Combine(folder, "skin_FACE_Pale_S.png"), StudioFixture.Skin(64, 0.3f, 0.3f, 0.3f, 4));
        File.WriteAllBytes(Path.Combine(folder, "skin_FACE_Tan_S.png"), StudioFixture.Skin(64, 0.5f, 0.5f, 0.5f, 5));
        var view = Convert(folder);
        Assert.Equal("face specular", PickerRow(view).Role);

        Pick(view, ConvertVariants.All);

        Assert.True(view.CanBuild, view.ProblemsText);
        Assert.Contains(view.Sources, s => s.Role == "Note" && s.Value.Contains("the specular maps are not converted", StringComparison.Ordinal));
        var job = JobFile.Parse(view.JobJson);
        Assert.False(job.Parameters.ContainsKey("variants"));
        Assert.DoesNotContain("specular", job.Parameters["types"]!.GetValue<string>());
        var names = JobRunner.Run(job, _fixture.Data).Files.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Contains(names, n => n.StartsWith("skin_FACE_", StringComparison.Ordinal));
    }

    [Fact]
    public void Makeup_lip_and_eye_files_the_mode_leaves_out_are_named_with_the_way_to_convert_them()
    {
        var folder = SyntheticDaz.WriteSkin(_fixture.Combine("skins", "Extras"));
        var view = Convert(folder);
        Assert.DoesNotContain(view.Sources, s => s.Role == "Left out");

        foreach (var name in new[] { "skinMU01", "skinMU02", "skinLips01", "skinEyes01", "skinTeeth" })
            File.WriteAllBytes(Path.Combine(folder, name + ".png"), StudioFixture.Skin(64, 0.6f, 0.4f, 0.3f, 9));
        view.Refresh();

        Assert.Equal("2 make-up, 1 lip and 1 eye files aren't converted here. To convert them too, choose Whole set at the top.",
            Assert.Single(view.Sources, s => s.Role == "Left out").Value);
        Assert.True(view.CanBuild, view.ProblemsText); // a hint, not a problem
    }

    [Fact]
    public void Coming_back_to_the_folder_shows_the_last_choice_for_the_same_files_only()
    {
        var folder = TwoImagesFor("FACE");
        var other = SyntheticDaz.WriteSkin(_fixture.Combine("skins", "Other"));
        var view = Convert(folder);
        Pick(view, ConvertVariants.All);

        view.SourceFolder = other;
        Assert.DoesNotContain(view.Sources, s => s.Picker is not null);
        view.SourceFolder = folder;

        Assert.True(view.CanBuild, view.ProblemsText);
        Assert.Equal(ConvertVariants.All, PickerRow(view).Picker!.Selected!.Value);

        // A third face image: other candidates, so the picker asks again.
        File.WriteAllBytes(Path.Combine(folder, "skin_FACE_Olive.png"), StudioFixture.Skin(64, 0.5f, 0.4f, 0.3f, 11));
        view.Refresh();
        Assert.False(view.CanBuild);
        Assert.Null(PickerRow(view).Picker!.Selected);
        Assert.Equal(4, PickerRow(view).Picker!.Items.Count);
    }
}
