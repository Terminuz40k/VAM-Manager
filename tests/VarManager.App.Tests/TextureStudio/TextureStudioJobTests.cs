using VarManager.App.TextureStudio;
using VarManager.Textures.Brows;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-1 acceptance: the Texture Studio builds a valid job.json from the UI for each tab. Each test sets
/// the tab up as a user would, takes the job.json text the tab shows, parses it like vmtex does and
/// hands it to the real job handlers: the runner's checks (type, parameter names, inputs, output
/// folder) always, and a full run of the handler where the synthetic files make one meaningful.
/// </summary>
public class TextureStudioJobTests : IDisposable
{
    private readonly StudioFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    /// <summary>Every tab, and each step or operation in it that builds a different job.</summary>
    public static TheoryData<string, string> Variants => new()
    {
        { "body-swap", "tone" },
        { "body-swap", "tone-spatial" },
        { "body-swap", "seam" },
        { "body-swap", "both" },
        { "body-swap", "face" },
        { "cleanup", "face" },
        { "cleanup", "torso" },
        { "cleanup", "limbs" },
        { "brows", BrowsTabViewModel.Detect },
        { "brows", BrowsTabViewModel.Remove },
        { "brows", BrowsTabViewModel.Generate },
        { "convert", "v4" },
    };

    /// <summary>Sets a tab up for one variant and returns it, its job built.</summary>
    internal static StudioTabViewModel Arrange(StudioFixture fixture, string tab, string variant)
    {
        var studio = fixture.Studio;
        fixture.PickBoth();
        switch (tab)
        {
            case "body-swap":
                studio.SelectedTab = studio.BodySwap;
                // tone, tone-spatial: the tone match alone; seam: the neck seam alone; both: the two in the
                // body direction (the default); face: the two in the face direction.
                studio.BodySwap.ToneOn = variant != "seam";
                studio.BodySwap.SeamOn = variant is "seam" or "both" or "face";
                studio.BodySwap.SelectDirection(variant == "face" ? BodySwapTabViewModel.DirectionFace : BodySwapTabViewModel.DirectionBody);
                studio.BodySwap.SelectMode(variant == "tone-spatial" ? "spatial" : "global");
                return studio.BodySwap;
            case "cleanup":
                studio.SelectedTab = studio.Cleanup;
                studio.Cleanup.SelectTile(variant);
                return studio.Cleanup;
            case "brows":
                studio.SelectedTab = studio.Brows;
                studio.Brows.SelectOperation(variant);
                return studio.Brows;
            default:
                studio.SelectedTab = studio.Convert;
                studio.Convert.SourceFolder = SyntheticDaz.WriteSkin(fixture.Combine("skins", "V4 Skin"));
                studio.Convert.SelectRoute(variant);
                studio.Convert.Resolution = 2048;
                return studio.Convert;
        }
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Each_tab_builds_a_job_json_the_job_runner_accepts(string tab, string variant)
    {
        var view = Arrange(_fixture, tab, variant);

        Assert.True(view.CanBuild, view.ProblemsText);
        Assert.Empty(view.Problems);
        Assert.DoesNotContain(view.Sources, s => s.IsMissing);
        var job = JobFile.Parse(view.JobJson);
        var handler = JobRunner.Check(job, _fixture.Data);

        Assert.Equal(job.Type, handler.Type);
        Assert.All(job.Parameters.Select(p => p.Key), key => Assert.Contains(key, handler.ParameterNames!, StringComparer.OrdinalIgnoreCase));
        // Outputs only under the output roots (texture rule 2), in the tab's own folder.
        _fixture.Paths.Roots.Check(job.Output);
        Assert.Equal(view.OutputFolder, job.Output);
        Assert.Equal(job.Inputs.Count, view.Sources.Count(s => s.Detail is not null && !s.Role.StartsWith("Note", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("body-swap", "tone", "tone-match")]
    [InlineData("body-swap", "seam", "neck-seam")]
    [InlineData("body-swap", "both", "body-swap")]
    [InlineData("body-swap", "face", "body-swap")]
    [InlineData("cleanup", "torso", "clean")]
    [InlineData("brows", BrowsTabViewModel.Detect, "brow-detect")]
    [InlineData("brows", BrowsTabViewModel.Remove, "brow-remove")]
    [InlineData("brows", BrowsTabViewModel.Generate, "brow-remove")]
    [InlineData("convert", "v4", "convert")]
    public void Each_variant_builds_its_job_type(string tab, string variant, string type)
    {
        var job = JobFile.Parse(Arrange(_fixture, tab, variant).JobJson);

        Assert.Equal(type, job.Type);
    }

    [Fact]
    public void Tone_match_reads_the_looks_body_tiles_then_the_body_sets_then_the_dsf_files()
    {
        var view = Arrange(_fixture, "body-swap", "tone");
        var job = JobFile.Parse(view.JobJson);

        Assert.Equal("torso,limbs,genitals", job.Parameters["tiles"]!.GetValue<string>());
        Assert.Equal(8, job.Inputs.Count);
        Assert.All(job.Inputs.Take(3), i => Assert.Contains("Kestrel.Hana.1.var:/", i));
        Assert.All(job.Inputs.Skip(3).Take(3), i => Assert.Contains("Moss.Tan.1.var:/", i));
        Assert.EndsWith("Genesis2Female.dsf", job.Inputs[6]);
        Assert.EndsWith("Base Female.dsf", job.Inputs[7]);
        Assert.False(job.Parameters.ContainsKey("mode"));
    }

    [Theory]
    [InlineData("both", 12)]
    [InlineData("tone", 7)]
    [InlineData("tone-spatial", 7)]
    public void A_look_without_a_genitals_map_still_tones_the_body_sets_genitals(string variant, int inputs)
    {
        // T5-6: the look has torso, limbs and face but no genitals diffuse; the body set has all three.
        using var fixture = new StudioFixture(lookGenitals: false);
        var view = (BodySwapTabViewModel)Arrange(fixture, "body-swap", variant);

        Assert.True(view.CanBuild, view.ProblemsText);
        var job = JobFile.Parse(view.JobJson);
        var handler = JobRunner.Check(job, fixture.Data);
        Assert.All(job.Parameters.Select(p => p.Key), key => Assert.Contains(key, handler.ParameterNames!, StringComparer.OrdinalIgnoreCase));
        Assert.Equal("torso,limbs,genitals", job.Parameters["tiles"]!.GetValue<string>());
        Assert.Equal("genitals", job.Parameters["newOnlyTiles"]!.GetValue<string>());
        Assert.Equal(inputs, job.Inputs.Count);
        // The look's torso and limbs, then the body set's three tiles.
        var body = job.Inputs.Where(i => !i.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.All(body.Take(2), i => Assert.Contains("Kestrel.Hana.1.var:/", i));
        Assert.All(body.Skip(2).Take(3), i => Assert.Contains("Moss.Tan.1.var:/", i));
        Assert.EndsWith("genitalsD.png", body[4]);
        Assert.Contains(view.Sources, s => s.Role.StartsWith("Genitals (look has none)", StringComparison.Ordinal));
        Assert.Equal(job.Inputs.Count, view.Sources.Count(s => s.Detail is not null && !s.Role.StartsWith("Note", StringComparison.Ordinal)));
        // Spatial mode: the genitals get the global transform only, and the tab says so.
        Assert.Equal(variant == "tone-spatial", view.Sources.Any(s => s.Role == "Note" && s.Value.Contains("global tone match only", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_neck_seam_takes_specular_and_gloss_along_only_when_both_sets_have_them()
    {
        var view = Arrange(_fixture, "body-swap", "seam");
        var job = JobFile.Parse(view.JobJson);

        // The look has face specular and gloss and the body set torso specular and gloss: three pairs.
        Assert.Equal("diffuse,specular,gloss", job.Parameters["maps"]!.GetValue<string>());
        Assert.Equal(8, job.Inputs.Count);
        Assert.EndsWith("faceD.png", job.Inputs[2]);
        Assert.EndsWith("torsoD.png", job.Inputs[3]);
        Assert.Contains("Moss.Tan.1.var:/", job.Inputs[3]);
    }

    [Fact]
    public void Both_steps_are_on_by_default_and_build_one_body_swap_job_in_the_body_direction()
    {
        _fixture.PickBoth();
        _fixture.Studio.SelectedTab = _fixture.Studio.BodySwap;
        var view = _fixture.Studio.BodySwap;
        Assert.True(view.ToneOn && view.SeamOn);
        Assert.Equal(BodySwapTabViewModel.DirectionBody, view.Direction);

        var job = JobFile.Parse(view.JobJson);
        Assert.Equal(BodySwapJob.TypeName, job.Type);
        Assert.Equal("body", job.Parameters["direction"]!.GetValue<string>());
        Assert.Equal("torso,limbs,genitals", job.Parameters["tiles"]!.GetValue<string>());
        Assert.Equal("diffuse,specular,gloss", job.Parameters["maps"]!.GetValue<string>());
        Assert.Equal(0.7, job.Parameters["faceShare"]!.GetValue<double>());
        Assert.True(job.Parameters["strip"]!.GetValue<bool>());
        Assert.Equal("chroma", job.Parameters["abTransfer"]!.GetValue<string>()); // written out (T5-5)
        // Figure and UV set, the look's three body tiles, the body set's, the look's face diffuse, specular
        // and gloss, the body set's torso specular and gloss.
        Assert.Equal(13, job.Inputs.Count);
        Assert.EndsWith("Genesis2Female.dsf", job.Inputs[0]);
        Assert.All(job.Inputs.Skip(2).Take(3), i => Assert.Contains("Kestrel.Hana.1.var:/", i));
        Assert.All(job.Inputs.Skip(5).Take(3), i => Assert.Contains("Moss.Tan.1.var:/", i));
        Assert.All(job.Inputs.Skip(8).Take(3), i => Assert.Contains("Kestrel.Hana.1.var:/", i));
        Assert.EndsWith("faceD.png", job.Inputs[8]);
        Assert.All(job.Inputs.Skip(11), i => Assert.Contains("Moss.Tan.1.var:/", i));
        Assert.Contains("neck-seam_strip", view.ReviewSheetText);
    }

    [Fact]
    public void The_face_direction_has_its_own_face_share_and_refuses_the_spatial_mode()
    {
        var view = (BodySwapTabViewModel)Arrange(_fixture, "body-swap", "face");
        var job = JobFile.Parse(view.JobJson);
        Assert.Equal("face", job.Parameters["direction"]!.GetValue<string>());
        Assert.Equal(1.0, job.Parameters["faceShare"]!.GetValue<double>());
        Assert.Equal("separate", job.Parameters["abTransfer"]!.GetValue<string>()); // the face keeps separate (T5-5)

        view.FaceShare = 0.8;
        view.SelectDirection(BodySwapTabViewModel.DirectionBody);
        Assert.Equal(0.7, view.FaceShare);
        view.SelectDirection(BodySwapTabViewModel.DirectionFace);
        Assert.Equal(0.8, view.FaceShare);

        view.SelectMode("spatial");
        Assert.False(view.CanBuild);
        Assert.Contains("Spatial mode works only", view.ProblemsText);
    }

    [Fact]
    public void Switching_both_steps_off_says_so_and_tone_alone_in_the_face_direction_is_a_body_swap_job()
    {
        var view = (BodySwapTabViewModel)Arrange(_fixture, "body-swap", "face");
        view.SeamOn = false;
        var job = JobFile.Parse(view.JobJson);
        Assert.Equal(BodySwapJob.TypeName, job.Type);
        Assert.False(job.Parameters["seam"]!.GetValue<bool>());
        Assert.False(job.Parameters.ContainsKey("faceShare"));
        Assert.Equal("separate", job.Parameters["abTransfer"]!.GetValue<string>());
        Assert.Contains("toned maps", view.ReviewSheetText);
        JobRunner.Check(job, _fixture.Data);

        view.ToneOn = false;
        Assert.False(view.CanBuild);
        Assert.Contains("Switch on", view.ProblemsText);
    }

    [Theory]
    [InlineData(BrowsTabViewModel.Remove, BrowRemoveJob.RemoveOnly)]
    [InlineData(BrowsTabViewModel.Generate, BrowRemoveJob.Generate)]
    public void Remove_and_remove_and_regrow_set_the_brow_remove_mode(string operation, string mode)
    {
        var job = JobFile.Parse(Arrange(_fixture, "brows", operation).JobJson);

        Assert.Equal(mode, job.Parameters["mode"]!.GetValue<string>());
        Assert.Equal("diffuse,normal", job.Parameters["roles"]!.GetValue<string>());
    }

    [Fact]
    public void The_neck_seam_takes_the_face_share_from_the_slider()
    {
        var view = (BodySwapTabViewModel)Arrange(_fixture, "body-swap", "seam");
        Assert.Equal(0.7, JobFile.Parse(view.JobJson).Parameters["faceShare"]!.GetValue<double>());

        view.FaceShare = 0.45;

        var job = JobFile.Parse(view.JobJson);
        Assert.Equal(0.45, job.Parameters["faceShare"]!.GetValue<double>());
        JobRunner.Check(job, _fixture.Data);
    }

    /// <summary>T5-6: the colour of nipples and genitals goes into both jobs that tone the body; "As the skin" builds the job as before.</summary>
    [Fact]
    public void The_feature_colour_goes_into_the_job_only_when_the_body_is_toned()
    {
        var view = (BodySwapTabViewModel)Arrange(_fixture, "body-swap", "tone");
        Assert.Equal("natural", JobFile.Parse(view.JobJson).Parameters["featureColour"]!.GetValue<string>());
        JobRunner.Check(JobFile.Parse(view.JobJson), _fixture.Data);

        view.SeamOn = true;
        view.SelectFeatureColour("vibrant");
        var job = JobFile.Parse(view.JobJson);
        Assert.Equal(BodySwapJob.TypeName, job.Type);
        Assert.Equal("vibrant", job.Parameters["featureColour"]!.GetValue<string>());
        JobRunner.Check(job, _fixture.Data);

        view.SelectFeatureColour("skin");
        Assert.False(JobFile.Parse(view.JobJson).Parameters.ContainsKey("featureColour"));

        view.SelectFeatureColour("look");
        Assert.True(view.ShowsFeatureColours);
        view.SelectDirection(BodySwapTabViewModel.DirectionFace);
        Assert.False(view.ShowsFeatureColours);
        Assert.False(JobFile.Parse(view.JobJson).Parameters.ContainsKey("featureColour"));
        view.SelectDirection(BodySwapTabViewModel.DirectionBody);
        view.ToneOn = false;
        Assert.False(view.ShowsFeatureColours);
        Assert.False(JobFile.Parse(view.JobJson).Parameters.ContainsKey("featureColour"));
    }

    [Fact]
    public void A_job_runs_after_a_change_of_options_too()
    {
        var view = (BodySwapTabViewModel)Arrange(_fixture, "body-swap", "tone");
        view.Strength = 0.5;

        var job = JobFile.Parse(view.JobJson);
        Assert.Equal(0.5, job.Parameters["strength"]!.GetValue<double>());
        Assert.Equal("chroma", job.Parameters["abTransfer"]!.GetValue<string>()); // tone-match names its a/b transfer (T5-5)
        JobRunner.Check(job, _fixture.Data);
    }

    /// <summary>
    /// The converter runs end to end on the synthetic DAZ library: the job the Convert tab builds is one
    /// the real handler accepts and completes (route, maps, types, DAZ folders, cache).
    /// </summary>
    [Fact]
    public void The_convert_job_runs_with_the_real_handler()
    {
        var view = Arrange(_fixture, "convert", "v4");
        var job = JobFile.Parse(view.JobJson);

        var result = JobRunner.Run(job, _fixture.Data);

        Assert.Contains(result.Files, f => Path.GetFileName(f.Path).StartsWith("V4 Skin_torso_D_", StringComparison.Ordinal));
        Assert.All(result.Files, f => Assert.StartsWith(_fixture.Paths.Roots.Staging, f.Path, StringComparison.OrdinalIgnoreCase));
        view.Refresh();
        Assert.True(view.HasReviewSheet);
        Assert.Contains("_review_", view.ReviewSheetPath);
    }
}
