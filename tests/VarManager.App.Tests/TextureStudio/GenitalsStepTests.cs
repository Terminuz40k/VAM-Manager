using System.Text;
using System.Text.Json.Nodes;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Fixtures;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tests;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T11-8d: the donor picker (thumbnails, refused donors shown and not pickable, the look's choice in
/// user.json and the default in settings) and the genitals step (on and off, built after a run from the
/// torso the run made, built again when the torso is made again, and Build now after another donor).
/// Body swap runs a stand-in that writes a 512 px torso of the procedural T11-8 layout, lighter as the
/// tone strength goes up; the genitals tile is the real job.
/// </summary>
public class GenitalsStepTests : IDisposable
{
    private static readonly TimeSpan Limit = TextureStudioRunTests.Limit;

    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    /// <summary>Stands in for body-swap: a torso diffuse whose tone follows "strength", and the report naming it.</summary>
    internal sealed class FakeBodySwap : IJobHandler
    {
        public string Type => BodySwapJob.TypeName;

        public void Run(JobContext context)
        {
            var strength = (float)context.Parameters.GetDouble("strength", 1);
            var torso = GenitalLayout.Torso();
            foreach (var plane in torso.Planes)
            {
                for (var i = 0; i < plane.Length; i++)
                    plane[i] *= 0.7f + 0.25f * strength;
            }
            var file = context.Output.WritePng("torsoD_tone", torso);
            var report = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["maps"] = new JsonObject { ["torso"] = new JsonObject { ["diffuse"] = new JsonObject { ["output"] = Path.GetFileName(file.Path) } } },
            };
            context.Output.Write("body-swap_report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString()));
            context.Output.Write("neck-seam_strip", ".png", Encoding.UTF8.GetBytes("sheet"));
        }
    }

    private StudioFixture Fixture(string? defaultDonor = null, Func<string, string?, string?>? pickFile = null)
    {
        var registry = new JobRegistry().Register(new FakeBodySwap()).Register(new GenitalsTileJob());
        var fixture = new StudioFixture(registry: registry, genitals: true, defaultDonor: defaultDonor, pickFile: pickFile);
        _fixtures.Add(fixture);
        return fixture;
    }

    /// <summary>The body swap tab with the look and body set picked, its donor list loaded.</summary>
    private static (BodySwapTabViewModel Tab, StudioGenitalsStepViewModel Step) BodySwap(StudioFixture fixture)
    {
        var tab = (BodySwapTabViewModel)TextureStudioJobTests.Arrange(fixture, "body-swap", "both");
        var step = tab.Genitals!;
        step.List.Pending.GetAwaiter().GetResult();
        Assert.True(step.List.IsLoaded);
        Assert.True(tab.CanBuild, string.Join(" ", tab.Problems));
        return (tab, step);
    }

    /// <summary>A valid donor of its own: the procedural genitals map, darker, in a folder of the test.</summary>
    private static string DonorFile(StudioFixture fixture)
    {
        var donor = GenitalLayout.Genitals();
        foreach (var plane in donor.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] *= 0.8f;
        }
        var path = Path.Combine(Directory.CreateDirectory(fixture.Combine("donors", "Darker")).FullName, "genitalsD.png");
        ImageIO.SavePng(donor, path);
        return path;
    }

    private static List<StudioRun> GenitalRuns(StudioTabViewModel tab) =>
        tab.History.Select(h => h.Run).Where(r => r.JobType == GenitalsTileJob.TypeName && r.Result == StudioRunResults.Done).ToList();

    [Fact]
    public void Picker_lists_the_donors_with_thumbnails_and_refused_ones_with_their_reason()
    {
        var fixture = Fixture();
        var (_, step) = BodySwap(fixture);

        // FemaleBase first, usable, with its thumbnail; the look's own 256 px genitals map is listed but refused.
        var femaleBase = step.Items[0];
        Assert.Equal(GenitalDonorKeys.FemaleBase, femaleBase.Key);
        Assert.True(femaleBase.IsValid);
        Assert.NotNull(femaleBase.Thumbnail);
        Assert.True(femaleBase.IsDefault);
        Assert.Equal("VaM's own maps", femaleBase.Origin);
        var refused = step.Items.Where(i => !i.IsValid).ToList();
        Assert.NotEmpty(refused);
        Assert.All(refused, i => Assert.False(string.IsNullOrWhiteSpace(i.Problem)));
        Assert.Contains(refused, i => i.Origin.StartsWith("In your library", StringComparison.Ordinal));

        // The default (FemaleBase) is picked; a refused donor can't be picked.
        Assert.Same(femaleBase, step.Selected);
        step.Selected = refused[0];
        Assert.Same(femaleBase, step.Selected);
        Assert.Null(fixture.User.GenitalDonor(fixture.Studio.Look!.Key));
        Assert.StartsWith("Uses VaM default (FemaleBase), the default donor.", step.DonorText);
    }

    [Fact]
    public async Task An_added_donor_is_listed_and_the_looks_choice_and_the_default_are_stored()
    {
        string? path = null;
        var fixture = Fixture(pickFile: (_, _) => path);
        var (tab, step) = BodySwap(fixture);
        path = DonorFile(fixture);

        Assert.True(step.List.AddDonorCommand.CanExecute(null));
        step.List.AddDonorCommand.Execute(null);
        await step.List.Pending.WaitAsync(Limit);
        Assert.Equal([path], fixture.GenitalSettings.AddedDonors!);
        Assert.Equal(1, fixture.SettingsSaves);
        var added = step.Items.Single(i => i.Origin == "Added by you");
        Assert.True(added.IsValid, added.Problem);
        Assert.NotNull(added.Thumbnail);

        // Picking it stores it for the look (user.json); the card says so.
        var look = fixture.Studio.Look!;
        step.Selected = added;
        Assert.Same(added, step.Selected);
        Assert.True(GenitalDonorKeys.Same(fixture.User.GenitalDonor(look.Key), added.Key));
        Assert.True(added.IsLookChoice);
        Assert.True(step.HasLookChoice);
        Assert.Contains("chosen for Hana", step.DonorText);
        var reloaded = new Core.User.UserStore(fixture.Data);
        reloaded.Load();
        Assert.True(GenitalDonorKeys.Same(reloaded.GenitalDonor(look.Key), added.Key));

        // Make default: settings; Use the default: the look's choice is forgotten.
        step.MakeDefaultCommand.Execute(null);
        Assert.True(GenitalDonorKeys.Same(fixture.GenitalSettings.DefaultDonor, added.Key));
        Assert.True(added.IsDefault);
        Assert.False(step.Items[0].IsDefault);
        step.UseDefaultCommand.Execute(null);
        Assert.Null(fixture.User.GenitalDonor(look.Key));
        Assert.Same(added, step.Selected);
        Assert.Contains("the default donor", step.DonorText);

        // FemaleBase as the default is stored as no default, as settings were before.
        step.Selected = step.Items[0];
        step.MakeDefaultCommand.Execute(null);
        Assert.Null(fixture.GenitalSettings.DefaultDonor);

        // With no look picked, a pick becomes the default.
        fixture.Studio.Looks.Selected = null;
        step.Selected = added;
        Assert.True(GenitalDonorKeys.Same(fixture.GenitalSettings.DefaultDonor, added.Key));
        Assert.Equal(tab.Genitals, step);
    }

    [Fact]
    public async Task The_step_is_off_without_a_default_donor_and_a_run_then_builds_no_tile()
    {
        var fixture = Fixture();
        var (tab, step) = BodySwap(fixture);
        Assert.False(step.IsOn);
        Assert.StartsWith("Off:", step.StatusText);

        await tab.RunAsync().WaitAsync(Limit);
        Assert.False(tab.RunFailed, tab.RunStatus);
        Assert.Empty(GenitalRuns(tab));
        Assert.DoesNotContain(tab.RunOutputs, o => o.Name.Contains("genitals", StringComparison.Ordinal));
        // The newest torso has no tile: Build now makes it with the donor shown.
        Assert.True(step.NeedsBuild);
        Assert.Contains("has no genitals tile yet", step.StatusText);
        Assert.True(step.BuildNowCommand.CanExecute(null));

        await tab.BuildGenitalsNowAsync().WaitAsync(Limit);
        var built = Assert.Single(GenitalRuns(tab));
        Assert.Contains(built.Outputs, o => Path.GetFileName(o).StartsWith("genitals_D_", StringComparison.Ordinal));
        Assert.False(step.NeedsBuild);
        Assert.StartsWith("Built from the newest torso", step.StatusText);
        Assert.True(step.HasSheet);
    }

    [Fact]
    public async Task With_a_default_donor_the_step_is_on_and_each_new_torso_gets_its_own_tile()
    {
        var fixture = Fixture(defaultDonor: GenitalDonorKeys.FemaleBase);
        var (tab, step) = BodySwap(fixture);
        Assert.True(step.IsOn);

        await tab.RunAsync().WaitAsync(Limit);
        Assert.False(tab.RunFailed, tab.RunStatus);
        Assert.EndsWith("genitals tile: done.", tab.RunStatus);
        var first = Assert.Single(GenitalRuns(tab));
        var torso = tab.RunOutputs.Single(o => o.Name.StartsWith("torsoD_tone_", StringComparison.Ordinal)).Path;
        Assert.Equal(torso, JobFile.Parse(first.Job).Inputs[1]);
        Assert.True(GenitalDonorKeys.Same(JobFile.Parse(first.Job).Parameters["donor"]!.GetValue<string>(), GenitalDonorKeys.FemaleBase));
        // The genitals files are listed with the run's; the tab's own review sheet stays the body swap's.
        Assert.Contains(tab.RunOutputs, o => o.Name.StartsWith("genitals_D_", StringComparison.Ordinal));
        Assert.Contains("neck-seam_strip_", tab.ReviewSheetPath);
        Assert.False(step.NeedsBuild);
        Assert.True(step.HasSheet);
        Assert.StartsWith(fixture.Paths.Roots.Staging, first.OutputFolder, StringComparison.OrdinalIgnoreCase);

        // The torso changes (another tone strength): the run builds the tile again, from the new torso.
        tab.Strength = 0.4;
        await tab.Pending.WaitAsync(Limit);
        await tab.RunAsync().WaitAsync(Limit);
        var runs = GenitalRuns(tab);
        Assert.Equal(2, runs.Count);
        var newTorso = tab.RunOutputs.Single(o => o.Name.StartsWith("torsoD_tone_", StringComparison.Ordinal)).Path;
        Assert.NotEqual(torso, newTorso);
        Assert.Equal(newTorso, JobFile.Parse(runs[0].Job).Inputs[1]);
        Assert.NotEqual(runs[0].OutputFolder, runs[1].OutputFolder);
        var newTile = runs[0].Outputs.Single(o => Path.GetFileName(o).StartsWith("genitals_D_", StringComparison.Ordinal));
        var oldTile = runs[1].Outputs.Single(o => Path.GetFileName(o).StartsWith("genitals_D_", StringComparison.Ordinal));
        Assert.NotEqual(Path.GetFileName(oldTile), Path.GetFileName(newTile));

        // Re-run from the history makes the tile for that torso again (here: the same bytes, the same files).
        await tab.RerunAsync(tab.History.First(h => h.Run.JobType == BodySwapJob.TypeName)).WaitAsync(Limit);
        Assert.Equal(3, GenitalRuns(tab).Count);
        Assert.Equal(newTorso, JobFile.Parse(GenitalRuns(tab)[0].Job).Inputs[1]);
    }

    private static string? Colour(StudioRun run) => JobFile.Parse(run.Job).Parameters["featureColour"]?.GetValue<string>();

    /// <summary>T5-6: the tile takes the colour its torso was made with, not the one on screen now.</summary>
    [Fact]
    public async Task A_rerun_builds_the_tile_in_the_colour_of_that_run()
    {
        var fixture = Fixture(defaultDonor: GenitalDonorKeys.FemaleBase);
        var (tab, step) = BodySwap(fixture);
        tab.SelectFeatureColour("vibrant");
        await tab.Pending.WaitAsync(Limit);
        await tab.RunAsync().WaitAsync(Limit);
        Assert.False(tab.RunFailed, tab.RunStatus);
        Assert.Equal("vibrant", Colour(GenitalRuns(tab)[0]));

        tab.SelectFeatureColour("skin");
        await tab.Pending.WaitAsync(Limit);
        Assert.False(step.NeedsBuild, step.StatusText); // the newest torso is still the vibrant one
        await tab.RerunAsync(tab.History.First(h => h.Run.JobType == BodySwapJob.TypeName)).WaitAsync(Limit);
        Assert.Equal(2, GenitalRuns(tab).Count);
        Assert.Equal("vibrant", Colour(GenitalRuns(tab)[0]));

        // A run as the skin has no colour in its job, nor has its tile.
        await tab.RunAsync().WaitAsync(Limit);
        Assert.Equal(3, GenitalRuns(tab).Count);
        Assert.Null(Colour(GenitalRuns(tab)[0]));
        Assert.False(step.NeedsBuild, step.StatusText);
    }

    [Fact]
    public async Task Build_now_uses_the_torsos_colour_and_a_tile_in_another_colour_is_not_current()
    {
        var fixture = Fixture();
        var (tab, step) = BodySwap(fixture);
        tab.SelectFeatureColour("vibrant");
        await tab.Pending.WaitAsync(Limit);
        await tab.RunAsync().WaitAsync(Limit);
        Assert.Empty(GenitalRuns(tab));
        tab.SelectFeatureColour("skin");
        await tab.Pending.WaitAsync(Limit);
        Assert.True(step.NeedsBuild);

        // A tile of that torso without the colour (built before this was fixed) doesn't count as built.
        await tab.BuildGenitalsNowAsync().WaitAsync(Limit);
        var built = Assert.Single(GenitalRuns(tab));
        Assert.Equal("vibrant", Colour(built));
        Assert.False(step.NeedsBuild);
        var old = JobFile.Parse(built.Job);
        old.Parameters.Remove("featureColour");
        built.Job = old.ToJson();
        step.Update();
        Assert.True(step.NeedsBuild);
        Assert.Contains("another colour", step.StatusText);
    }

    /// <summary>T5-6: a cleaned or leveled torso has the colour of the swap that made it, also from a copy of its file.</summary>
    [Fact]
    public void The_colour_of_a_torso_is_found_through_the_runs_that_made_it()
    {
        static StudioRun Run(JobFile job, params string[] outputs) =>
            new() { Job = job.ToJson(), JobType = job.Type, Result = StudioRunResults.Done, Outputs = [.. outputs] };
        JobFile Swap(string? colour)
        {
            var job = new JobFile { Type = BodySwapJob.TypeName, Inputs = ["f.dsf", "u.dsf", "look/torso.png", "body/torso.png", "look/face.png"], Parameters = new JsonObject { ["tiles"] = "torso" } };
            if (colour is not null)
                job.Parameters["featureColour"] = colour;
            return job;
        }
        static JobFile Clean(string torso) => new()
        {
            Type = CleanupTabViewModel.CleanJobType,
            Inputs = ["f.dsf", "u.dsf", "x/torsoS.png", torso],
            Parameters = new JsonObject { ["tile"] = "torso", ["roles"] = "specular,diffuse" },
        };
        const string swapped = @"C:\out\torso_tone_12ab34_neckseam_56cd78.png", cleaned = @"C:\out2\torso_tone_12ab34_neckseam_56cd78_clean_9a9a9a.png";
        var history = new List<StudioRun> { Run(Swap("vibrant"), swapped), Run(Clean(swapped), cleaned) };

        Assert.Equal("vibrant", GenitalsTorsos.ColourOf(Swap("vibrant"), []));
        Assert.Equal("skin", GenitalsTorsos.ColourOf(Swap(null), []));
        Assert.Equal("vibrant", GenitalsTorsos.ColourOf(Clean(swapped), history));
        Assert.Equal("vibrant", GenitalsTorsos.ColourOf(Clean(cleaned), history)); // cleaned twice
        Assert.Equal("vibrant", GenitalsTorsos.ColourOf(Clean("A.Look.1:/Custom/Atom/Person/Textures/x/" + Path.GetFileName(swapped)), history));
        var level = new JobFile { Type = NeckSeamJob.TypeName, Inputs = ["f.dsf", "u.dsf", "look/face.png", swapped] };
        Assert.Equal("vibrant", GenitalsTorsos.ColourOf(level, history));

        // Another file of the same plain name says nothing; nor does a swap that left the body as it was.
        Assert.Null(GenitalsTorsos.ColourOf(Clean(@"D:\other\torsoD.png"), [Run(Swap("vibrant"), @"C:\out\torsoD.png")]));
        var toFace = Swap(null);
        toFace.Parameters["direction"] = "face";
        Assert.Null(GenitalsTorsos.ColourOf(toFace, history));
        toFace.Inputs[3] = swapped;
        Assert.Equal("vibrant", GenitalsTorsos.ColourOf(toFace, history));
    }

    [Fact]
    public async Task The_tiles_report_says_when_the_torsos_colour_is_not_known_or_not_copied()
    {
        var fixture = Fixture(defaultDonor: GenitalDonorKeys.FemaleBase);
        var (tab, step) = BodySwap(fixture);
        tab.SelectFeatureColour("look");
        await tab.Pending.WaitAsync(Limit);
        await tab.RunAsync().WaitAsync(Limit);
        var run = GenitalRuns(tab)[0];
        Assert.Equal("natural", Colour(run));
        Assert.Contains("Like the look", File.ReadAllText(run.Outputs.Single(o => Path.GetFileName(o).Contains("_report_", StringComparison.Ordinal))));
        Assert.False(step.NeedsBuild, step.StatusText);

        var torso = new Dictionary<string, string> { [TextureSlots.Diffuse] = "torsoD.png" };
        var donor = step.List.Pick(null, out _)!;
        var unknown = step.List.CreateJob(torso, donor, null)!;
        Assert.False(unknown.Parameters.ContainsKey("featureColour"));
        Assert.Contains("Body swap run", unknown.Parameters["featureColourNote"]!.GetValue<string>());
        Assert.False(step.List.CreateJob(torso, donor, "skin")!.Parameters.ContainsKey("featureColourNote"));
    }

    [Fact]
    public async Task Another_donor_for_the_look_marks_the_tile_to_build_again()
    {
        var fixture = Fixture(defaultDonor: GenitalDonorKeys.FemaleBase);
        var (tab, step) = BodySwap(fixture);
        await tab.RunAsync().WaitAsync(Limit);
        Assert.False(step.NeedsBuild);

        await step.List.AddDonor(DonorFile(fixture)).WaitAsync(Limit);
        step.Selected = step.Items.Single(i => i.Origin == "Added by you");
        Assert.True(step.NeedsBuild);
        Assert.Contains("another donor", step.StatusText);

        await tab.BuildGenitalsNowAsync().WaitAsync(Limit);
        var runs = GenitalRuns(tab);
        Assert.Equal(2, runs.Count);
        Assert.True(GenitalDonorKeys.Same(JobFile.Parse(runs[0].Job).Parameters["donor"]!.GetValue<string>(), step.Selected!.Key));
        Assert.False(step.NeedsBuild);
        Assert.Equal("Genitals tile: done.", tab.RunStatus);
    }

    [Fact]
    public async Task A_torso_made_again_with_the_same_diffuse_but_another_normal_needs_a_new_tile()
    {
        var fixture = Fixture(defaultDonor: GenitalDonorKeys.FemaleBase);
        var (tab, step) = BodySwap(fixture);
        var look = fixture.Studio.Look!;
        var folder = Directory.CreateDirectory(fixture.Combine("runs", "swap")).FullName;
        var diffuse = Path.Combine(folder, "torsoD_tone_00000001.png");
        var normal = Path.Combine(folder, "torsoN_neckseam_00000002.png");
        File.WriteAllBytes(diffuse, [1]);
        File.WriteAllBytes(normal, [2]);
        var report = Path.Combine(folder, "body-swap_report_00000003.json");
        File.WriteAllText(report, """
            { "maps": { "torso": { "diffuse": { "output": "torsoD_tone_00000001.png" }, "normal": { "output": "torsoN_neckseam_00000002.png" } } } }
            """);
        var started = DateTimeOffset.Now.AddHours(-1);
        StudioRun Record(string type, string job, IReadOnlyList<string> outputs, int minute)
        {
            var run = new StudioRun
            {
                Id = Guid.NewGuid().ToString("N"), Tab = tab.Key, Subject = look.Key, SubjectLabel = look.Label,
                Job = job, JobType = type, OutputFolder = folder, Outputs = outputs.ToList(), Result = StudioRunResults.Done,
                Started = started.AddMinutes(minute), Finished = started.AddMinutes(minute).AddSeconds(30),
            };
            fixture.Studio.Runs.History.Record(run);
            return run;
        }
        var swap = new JobFile { Type = BodySwapJob.TypeName, Output = folder };
        var femaleBase = FemaleBaseMaps.Folder(fixture.Vam);
        var template = step.List.TemplatePath!;
        var donor = new Dictionary<string, string> { [TextureSlots.Diffuse] = Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse) };

        // A tile built from an earlier torso that had the same diffuse but no normal: not the newest torso's tile.
        Record(GenitalsTileJob.TypeName, GenitalsTileJob.Create(template, new Dictionary<string, string> { [TextureSlots.Diffuse] = diffuse }, donor,
            GenitalDonorKeys.FemaleBase, femaleBase).ToJson(), [], 0);
        Record(BodySwapJob.TypeName, swap.ToJson(), [diffuse, normal, report], 1);
        tab.Strength = 0.5; // a refresh reads the history again
        await tab.Pending.WaitAsync(Limit);
        step.Update();
        Assert.True(step.NeedsBuild, step.StatusText);
        Assert.False(step.HasSheet);

        // A tile from exactly that torso (diffuse and normal) is current.
        var torso = new Dictionary<string, string> { [TextureSlots.Diffuse] = diffuse, [TextureSlots.Normal] = normal };
        Record(GenitalsTileJob.TypeName, GenitalsTileJob.Create(template, torso, donor, GenitalDonorKeys.FemaleBase, femaleBase).ToJson(), [], 2);
        tab.Strength = 0.6;
        await tab.Pending.WaitAsync(Limit);
        step.Update();
        Assert.False(step.NeedsBuild, step.StatusText);
        Assert.StartsWith("Built from the newest torso", step.StatusText);
    }

    [Fact]
    public async Task No_template_says_where_to_put_it_and_nothing_is_built()
    {
        var fixture = Fixture(defaultDonor: GenitalDonorKeys.FemaleBase);
        foreach (var file in Directory.GetFiles(fixture.Paths.DazFilesFolder!, GenitalTemplate.FileName, SearchOption.AllDirectories))
            File.Delete(file);
        var (_, step) = BodySwap(fixture);
        step.List.ReloadCommand.Execute(null);
        await step.List.Pending.WaitAsync(Limit);
        Assert.Contains(GenitalTemplate.FileName, step.Problem);
        Assert.Contains("DAZ files", step.Problem);
        Assert.Empty(step.Items);
        Assert.False(step.NeedsBuild);
    }

    [Fact]
    public void Cleanup_has_the_step_on_the_torso_only_and_Brows_has_none()
    {
        var fixture = Fixture();
        var cleanup = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        Assert.NotNull(cleanup.Genitals);
        Assert.Contains("torso", cleanup.Genitals!.Problem);
        cleanup.SelectTile("torso");
        cleanup.Genitals.Update();
        Assert.Null(cleanup.Genitals.Problem);
        Assert.Null(fixture.Studio.Brows.Genitals);
        Assert.NotNull(fixture.Studio.Convert.Genitals);
        // The donor list and the switch are one, shared by the tabs.
        Assert.Same(cleanup.Genitals.List, fixture.Studio.Convert.Genitals!.List);
    }

    [Fact]
    public void Without_a_genitals_host_no_tab_has_the_step()
    {
        using var fixture = new StudioFixture();
        Assert.Null(fixture.Studio.GenitalDonors);
        Assert.All(fixture.Studio.Tabs, t => Assert.Null(t.Genitals));
    }

    [Fact]
    public void The_torso_of_each_kind_of_run_is_found()
    {
        using var temp = new TempDirectory();
        var folder = temp.Path;

        // Convert: one set per output stem; roughness and other tiles are left out.
        var convert = new JobFile { Type = ConvertJob.TypeName };
        var sets = GenitalsTorsos.Of(convert, folder,
        [
            Path.Combine(folder, "skin_torso_D_0123abcd.png"), Path.Combine(folder, "skin_torso_N_1111aaaa.png"),
            Path.Combine(folder, "skin_torso_R_2222bbbb.png"), Path.Combine(folder, "skin_face_D_3333cccc.png"),
            Path.Combine(folder, "skin_b_torso_D_4444dddd.png"), Path.Combine(folder, "skin_review_5555eeee.png"),
        ]);
        Assert.Equal(2, sets.Count);
        Assert.Equal(Path.Combine(folder, "skin_b_torso_D_4444dddd.png"), sets[1][TextureSlots.Diffuse]);
        Assert.Equal([TextureSlots.Diffuse, TextureSlots.Normal], sets[0].Keys.Order());

        // Convert with outputs named after their sources (T11-10): the torso from the run's record; two sets share one.
        var record = Path.Combine(folder, "pair_outputs_0a1b2c.json");
        ConvertRecordSet Skin(string name, string torso) => new(name, ConvertRecord.Skin,
            [new("face", "diffuse", name + "HeadA_000001.png", []), new("torso", "diffuse", torso, []), new("torso", "normal", "PairTorsoB_N_000003.png", []), new("torso", "roughness", "PairTorsoR_000004.png", [])]);
        File.WriteAllText(record, new ConvertRecord([Skin("Ann", "PairTorsoA_000002.png"), Skin("Bea", "PairTorsoA_000002.png"), Skin("Cat", "CatTorso_000005.png"),
            new("AnnMU01", ConvertRecord.Makeup, [new("torso", "diffuse", "AnnMU01_torso_000006.png", [])])]).ToJson());
        Assert.Empty(GenitalsTorsos.Of(convert, folder, [record])); // files that are gone aren't offered
        foreach (var file in new[] { "PairTorsoA_000002.png", "PairTorsoB_N_000003.png", "CatTorso_000005.png" })
            File.WriteAllBytes(Path.Combine(folder, file), [1]);
        sets = GenitalsTorsos.Of(convert, folder, [record]);
        Assert.Equal(["PairTorsoA_000002.png", "CatTorso_000005.png"], sets.Select(s => Path.GetFileName(s[TextureSlots.Diffuse])));
        Assert.Equal([TextureSlots.Diffuse, TextureSlots.Normal], sets[0].Keys.Order());

        // Cleanup: the cleaned torso maps by role; detect-only and other tiles make none.
        var clean = new JobFile
        {
            Type = CleanupTabViewModel.CleanJobType,
            Inputs = ["fig.dsf", "uv.dsf", @"C:\a\Pkg.1.var:/Custom/Atom/Person/Textures/x/torsoD.png", @"C:\b\torsoS.jpg", @"C:\m\fix.png"],
            Parameters = new JsonObject { ["tile"] = "torso", ["roles"] = "diffuse,specular,fix" },
        };
        var files = new[] { "torsoD_clean_abcdef01.png", "torsoS_clean_abcdef02.png", "torso_clean_overlay_abcdef03.png", "torsoD_clean_edit_abcdef04.png" }
            .Select(f => Path.Combine(folder, f)).ToList();
        var cleaned = Assert.Single(GenitalsTorsos.Of(clean, folder, files));
        Assert.Equal(files[0], cleaned[TextureSlots.Diffuse]);
        Assert.Equal(files[1], cleaned[TextureSlots.Specular]);
        clean.Parameters["detectOnly"] = true;
        Assert.Empty(GenitalsTorsos.Of(clean, folder, files));
        clean.Parameters.Remove("detectOnly");
        clean.Parameters["tile"] = "face";
        Assert.Empty(GenitalsTorsos.Of(clean, folder, files));

        // Body swap: an output where a step wrote the map, else the body set's input.
        var report = Path.Combine(folder, "body-swap_report_0000aaaa.json");
        File.WriteAllText(report, """
            { "maps": { "torso": { "diffuse": { "output": "torsoD_tone_1234abcd.png" }, "specular": { "input": "C:/x/Pkg.2.var:/t/torsoS.jpg" } } } }
            """);
        var swapped = Assert.Single(GenitalsTorsos.Of(new JobFile { Type = BodySwapJob.TypeName }, folder, [report]));
        Assert.Equal(Path.Combine(folder, "torsoD_tone_1234abcd.png"), swapped[TextureSlots.Diffuse]);
        Assert.Equal("C:/x/Pkg.2.var:/t/torsoS.jpg", swapped[TextureSlots.Specular]);

        // Body swap's tone match alone: the toned torso (the body set's tiles follow the look's); direction face: the body set's torso.
        var tone = new JobFile
        {
            Type = ToneMatchJob.TypeName,
            Inputs = ["look/torsoD.png", "body/limbsD.png", "body/torsoD.png", "body/genitalsD.png", "fig.dsf", "uv.dsf"],
            Parameters = new JsonObject { ["tiles"] = "limbs,torso,genitals", ["newOnlyTiles"] = "limbs,genitals" },
        };
        var toned = new[] { "limbsD_tone_00000001.png", "torsoD_tone_00000002.png", "genitalsD_tone_00000003.png" }.Select(f => Path.Combine(folder, f)).ToList();
        Assert.Equal(toned[1], Assert.Single(GenitalsTorsos.Of(tone, folder, toned))[TextureSlots.Diffuse]);
        tone.Parameters["direction"] = "face";
        Assert.Equal("body/torsoD.png", Assert.Single(GenitalsTorsos.Of(tone, folder, [])) [TextureSlots.Diffuse]);

        // The neck seam alone: each torso map of the pairs (the face's is written first).
        var seam = new JobFile
        {
            Type = NeckSeamJob.TypeName,
            Inputs = ["fig.dsf", "uv.dsf", "look/D.png", "body/D.png", "look/faceN.png", "body/torsoN.png"],
            Parameters = new JsonObject { ["maps"] = "diffuse,normal" },
        };
        var leveled = new[] { "D_neckseam_0000000a.png", "D_neckseam_0000000b.png", "faceN_neckseam_0000000c.png", "torsoN_neckseam_0000000d.png" }
            .Select(f => Path.Combine(folder, f)).ToList();
        var seamSet = Assert.Single(GenitalsTorsos.Of(seam, folder, leveled));
        Assert.Equal(leveled[1], seamSet[TextureSlots.Diffuse]);
        Assert.Equal(leveled[3], seamSet[TextureSlots.Normal]);

        Assert.Empty(GenitalsTorsos.Of(new JobFile { Type = GenitalsTileJob.TypeName }, folder, files));
    }
}
