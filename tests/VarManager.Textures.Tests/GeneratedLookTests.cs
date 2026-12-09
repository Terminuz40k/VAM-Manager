using System.Text.Json.Nodes;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Shared;
using VarManager.Fixtures;
using VarManager.Textures.Cli;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Looks;

namespace VarManager.Textures.Tests;

/// <summary>
/// T8-2 generated look output: staging folder → pending changes queue → Apply into a temporary VaM
/// folder, reproducible job files, output roots, and job files without absolute paths. Synthetic
/// packages and procedural textures only.
/// </summary>
public class GeneratedLookTests : IDisposable
{
    private const string Creator = "Tester";
    private const string LookName = "Hana Swap";
    private const string Scene = "Kestrel.Hana.3:/Saves/scene/Hana.json";

    private readonly TempDir _temp = new();
    private readonly string _vam;
    private readonly string _data;
    private readonly string _work;
    private readonly TextureOutputRoots _roots;
    private readonly ActionLog _log;
    private readonly PendingQueue _queue;
    private readonly GeneratedLookService _service;

    public GeneratedLookTests()
    {
        _vam = _temp.File("VaM");
        _data = _temp.File("VarManagerData");
        _work = _temp.File("work");
        var addon = Path.Combine(_vam, "AddonPackages");
        Directory.CreateDirectory(_data);

        new VarBuilder("Kestrel", "Hana", 3)
            .AddTextureImage("Hana", "faceD.png", 8, 8, out var faceSelf)
            .AddTexturedScene("Hana",
                ("Person", "Female 1", new Dictionary<string, string> { ["faceDiffuseUrl"] = faceSelf, ["torsoDiffuseUrl"] = "torsoD.jpg" }),
                ("Person#2", "Female 1", new Dictionary<string, string>()))
            .AddTexturedPreset("Hana", new Dictionary<string, string> { ["faceDiffuseUrl"] = faceSelf })
            .Build(addon);
        new VarBuilder("Other", "Skin", 2)
            .AddTextureImage("Set", "faceN.png", 8, 8)
            .Build(addon);

        Directory.CreateDirectory(_work);
        ImageIO.SavePng(JobTests.Gradient(16, 16, 3), Path.Combine(_work, "torso_D.png"));
        ImageIO.SavePng(JobTests.Gradient(12, 12, 3), Path.Combine(_work, "torso_N.png"));
        File.WriteAllBytes(Path.Combine(_work, "limbs_D.jpg"), VarBuilder.TinyJpeg);

        _roots = TextureOutputRoots.ForDataFolder(_data, _temp.File("out"));
        _log = new ActionLog(_data);
        var vam = new NotRunning();
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, null), vam, new NoRecycleBin()), _log);
        _queue = new PendingQueue(_data, fileOps, vam, () => new QueueLocations(addon, null, null));
        _service = new GeneratedLookService(_roots, _queue, () => _vam);
    }

    public void Dispose() => _temp.Dispose();

    private JobFile LookJobFile(string appearance = Scene) => LookJob.Create(appearance, Creator, LookName,
    [
        new("torsoDiffuse", Path.Combine(_work, "torso_D.png")),
        new("torsoNormalUrl", Path.Combine(_work, "torso_N.png")),
        new("limbsDiffuse", Path.Combine(_work, "limbs_D.jpg")),
        new("faceNormal", "Other.Skin.latest:/Custom/Atom/Person/Textures/Other/Set/faceN.png"),
    ], atom: "Person");

    private string VamCustom => Path.Combine(_vam, "Custom");

    // --- staging → pending queue → apply ---------------------------------------------------------

    [Fact]
    public void Look_goes_from_staging_through_the_pending_queue_into_VaM()
    {
        var result = _service.Generate(LookJobFile(), _temp.Path);

        Assert.True(_roots.Contains(result.OutputFolder));
        Assert.StartsWith(Path.Combine(_data, "TextureStaging", "looks", Creator, LookName), result.OutputFolder);
        Assert.False(Directory.Exists(VamCustom)); // generating never touches VaM

        var staged = _service.Stage(result);
        Assert.NotNull(staged.Entry);
        Assert.Equal(GeneratedLookStager.Action, staged.Entry!.Action);
        Assert.Equal($"{Creator} / {LookName}", staged.Entry.Title);
        Assert.Single(_queue.Entries);
        Assert.All(staged.Entry.Steps, s => Assert.Equal(PendingStepKind.Copy, s.Kind));
        // textures, the job file, then the preset last
        Assert.Equal(5, staged.Staged.Count); // 3 copied maps + job + preset
        Assert.EndsWith(".vap", staged.Staged[^1]);
        Assert.False(Directory.Exists(VamCustom)); // staging never touches VaM

        var report = _queue.Apply(allowWhileVamRunning: false);

        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        Assert.Empty(_queue.Entries);
        foreach (var relative in staged.Staged)
            Assert.True(File.Exists(Path.Combine(_vam, relative)), relative);
        var logged = _log.ReadAll().Entries;
        Assert.Equal(staged.Staged.Count, logged.Count(e => e.Action == FileOpKind.Copy && e.Result == FileOpOutcome.Done));
        Assert.All(logged, e => Assert.False(string.IsNullOrEmpty(e.Sha256)));

        // The preset points at the installed files, VaM-folder relative, and keeps everything else.
        var textureFolder = $"Custom/Atom/Person/Textures/VarManager/{Creator}/{LookName}/";
        var preset = Directory.GetFiles(Path.Combine(_vam, "Custom", "Atom", "Person", "Appearance", "VarManager", Creator, LookName), "*.vap").Single();
        Assert.StartsWith($"Preset_{LookName}_", Path.GetFileName(preset));
        var slots = Textures(File.ReadAllText(preset));
        Assert.StartsWith(textureFolder + "torsoDiffuse_", (string)slots["torsoDiffuseUrl"]);
        Assert.StartsWith(textureFolder + "torsoNormal_", (string)slots["torsoNormalUrl"]);
        Assert.StartsWith(textureFolder + "limbsDiffuse_", (string)slots["limbsDiffuseUrl"]);
        Assert.EndsWith(".png", (string)slots["limbsDiffuseUrl"]); // the JPG became a lossless PNG
        Assert.Equal("Other.Skin.latest:/Custom/Atom/Person/Textures/Other/Set/faceN.png", slots["faceNormalUrl"]);
        Assert.Equal("Kestrel.Hana.3:/Custom/Atom/Person/Textures/Kestrel/Hana/faceD.png", slots["faceDiffuseUrl"]); // SELF:/ named
        foreach (var key in new[] { "torsoDiffuseUrl", "torsoNormalUrl", "limbsDiffuseUrl" })
            Assert.True(File.Exists(Path.Combine(_vam, ((string)slots[key]).Replace('/', Path.DirectorySeparatorChar))), key);
        Assert.Equal("true", slots["autoBlendGenitalTextures"]);
        Assert.DoesNotContain("SELF:/", File.ReadAllText(preset));

        // Copied PNG maps are the generated bytes, untouched.
        Assert.Equal(File.ReadAllBytes(Path.Combine(_work, "torso_D.png")), File.ReadAllBytes(Path.Combine(_vam, (string)slots["torsoDiffuseUrl"])));
    }

    [Fact]
    public void A_relative_texture_in_the_scene_names_its_package_entry()
    {
        var job = LookJob.Create(Scene, Creator, LookName, [new("faceNormal", Path.Combine(_work, "torso_N.png"))]);

        var result = _service.Generate(job, _temp.Path);

        var slots = Textures(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".vap")).Path));
        Assert.Equal("Kestrel.Hana.3:/Saves/scene/torsoD.jpg", slots["torsoDiffuseUrl"]); // was "torsoD.jpg", next to the scene
        Assert.Equal("", slots["limbsDiffuseUrl"]);
    }

    [Fact]
    public void Staging_again_after_apply_finds_everything_installed()
    {
        var result = _service.Generate(LookJobFile(), _temp.Path);
        _service.Stage(result);
        _queue.Apply(allowWhileVamRunning: false);

        var again = _service.Stage(_service.Generate(LookJobFile(), _temp.Path));

        Assert.Null(again.Entry);
        Assert.Empty(again.Staged);
        Assert.Equal(5, again.AlreadyInstalled.Count);
        Assert.Empty(_queue.Entries);
    }

    [Fact]
    public void A_preset_from_a_package_works_as_the_base()
    {
        var job = LookJobFile("Kestrel.Hana.3:/Custom/Atom/Person/Appearance/Kestrel/Preset_Hana.vap");
        job.Parameters.Remove("atom");

        var result = _service.Generate(job, _temp.Path);

        var preset = File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".vap")).Path);
        var slots = Textures(preset);
        Assert.Equal("Kestrel.Hana.3:/Custom/Atom/Person/Textures/Kestrel/Hana/faceD.png", slots["faceDiffuseUrl"]);
        Assert.StartsWith("Custom/Atom/Person/Textures/VarManager/", (string)slots["torsoDiffuseUrl"]);
        Assert.Contains("\"Gloss\" : \"6\"", preset); // the rest of the preset is kept
    }

    // --- reproducibility --------------------------------------------------------------------

    [Fact]
    public void Rerunning_the_installed_job_file_reproduces_every_file_byte_for_byte()
    {
        var first = _service.Generate(LookJobFile(), _temp.Path);
        var staged = _service.Stage(first);
        _queue.Apply(allowWhileVamRunning: false);
        var installedJob = Path.Combine(_vam, staged.Staged.Single(s => Path.GetFileName(s).StartsWith("job_")));

        // Run it again into a fresh staging folder, from VaM's copy.
        var job = JobFile.Load(installedJob);
        job.Output = Path.Combine(_roots.Staging, "rerun");
        var again = _service.Generate(job, Path.GetDirectoryName(installedJob)!);

        var rerun = LookFiles(again);
        Assert.Equal(staged.Staged.Order(StringComparer.Ordinal), rerun.Keys.Order(StringComparer.Ordinal));
        foreach (var (relative, path) in rerun)
            Assert.Equal(File.ReadAllBytes(Path.Combine(_vam, relative)), File.ReadAllBytes(path));
    }

    [Fact]
    public void Rerun_of_a_kept_job_goes_to_the_looks_staging_folder()
    {
        var first = _service.Generate(LookJobFile(), _temp.Path);
        var kept = first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_") && f.Path.Contains("Textures")).Path;

        var copyFolder = _temp.File("kept");
        Directory.CreateDirectory(copyFolder);
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(kept)!))
            File.Copy(file, Path.Combine(copyFolder, Path.GetFileName(file)));
        var again = _service.Rerun(Path.Combine(copyFolder, Path.GetFileName(kept)));

        Assert.Equal(first.OutputFolder, again.OutputFolder);
        Assert.All(again.Files.Where(f => f.Path.Contains("Custom")), f => Assert.False(f.Written)); // identical files already there
    }

    [Fact]
    public void Same_look_job_twice_gives_identical_files()
    {
        var job = LookJobFile();
        job.Output = Path.Combine(_roots.Staging, "a");
        var a = LookFiles(_service.Generate(job, _temp.Path));
        job.Output = Path.Combine(_roots.Staging, "b");
        var b = LookFiles(_service.Generate(job, _temp.Path));

        Assert.Equal(a.Keys.Order(StringComparer.Ordinal), b.Keys.Order(StringComparer.Ordinal));
        foreach (var key in a.Keys)
            Assert.Equal(File.ReadAllBytes(a[key]), File.ReadAllBytes(b[key]));
    }

    // --- output roots -------------------------------------------------------------------------

    [Theory]
    [InlineData("Custom/Atom/Person/Textures")]
    [InlineData("Custom/Atom/Person/Textures/VarManager/Tester/Hana Swap")]
    [InlineData("")]
    public void A_job_naming_a_folder_outside_the_output_roots_is_refused(string vamRelative)
    {
        var job = LookJobFile();
        job.Output = Path.Combine(_vam, vamRelative);

        Assert.Throws<JobRefusedException>(() => _service.Generate(job, _temp.Path));
        Assert.False(Directory.Exists(VamCustom));
        Assert.False(Directory.Exists(_roots.Staging));
    }

    [Fact]
    public void Output_roots_accept_the_staging_and_development_folders_only()
    {
        Assert.True(_roots.Contains(_roots.Staging));
        Assert.True(_roots.Contains(Path.Combine(_roots.Staging, "looks", "x")));
        Assert.True(_roots.Contains(Path.Combine(_temp.File("out"), "review")));
        Assert.False(_roots.Contains(_temp.File("outside")));
        Assert.False(_roots.Contains(_data));
        Assert.Throws<JobRefusedException>(() => _roots.Check(Path.Combine(_roots.Staging, "..", "elsewhere")));

        // Any job type, not only looks.
        var resave = new JobFile { Type = ResaveJob.TypeName, Inputs = [Path.Combine(_work, "torso_D.png")], Output = Path.Combine(_vam, "Custom", "x") };
        Assert.Throws<JobRefusedException>(() => _roots.Run(resave, _temp.Path));
        resave.Output = Path.Combine(_roots.Staging, "resave");
        Assert.NotEmpty(_roots.Run(resave, _temp.Path).Files);
    }

    [Fact]
    public void Staging_refuses_a_run_outside_the_roots()
    {
        var job = LookJobFile();
        job.Output = _temp.File("elsewhere");
        job.Packages = Path.Combine(_vam, "AddonPackages");
        var result = JobRunner.Run(job, _temp.Path); // vmtex's plain run, rule 1 only

        Assert.Throws<JobRefusedException>(() => _service.Stage(result));
        Assert.Empty(_queue.Entries);
    }

    [Fact]
    public void Vmtex_look_refuses_an_output_in_VaM_and_stages_a_good_run()
    {
        var jobPath = _temp.File("look.json");
        LookJobFile().Save(jobPath);

        Assert.Equal(Program.ExitRefused, Program.Main(["look", jobPath, "--data", _data, "--vam", _vam, "--out", Path.Combine(VamCustom, "Atom", "Person", "Textures")]));
        Assert.False(Directory.Exists(VamCustom));

        Assert.Equal(0, Program.Main(["look", jobPath, "--data", _data, "--vam", _vam, "--stage"]));
        var pending = new PendingQueue(_data, new FileOps(() => new FileOpsLocations(null, null), new NotRunning(), new NoRecycleBin()), new NotRunning(), () => new QueueLocations(null, null, null));
        var entry = Assert.Single(pending.Entries);
        Assert.Equal(GeneratedLookStager.Action, entry.Action);
        Assert.Equal(5, entry.Steps.Count);
        Assert.False(Directory.Exists(VamCustom));
    }

    // --- the kept job file ----------------------------------------------------------------------

    [Fact]
    public void The_kept_job_file_holds_no_absolute_paths()
    {
        var result = _service.Generate(LookJobFile(), _temp.Path);
        var kept = result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_") && f.Path.Contains("Textures")).Path;
        var json = JsonNode.Parse(File.ReadAllText(kept))!.AsObject();

        Assert.False(json.ContainsKey("output"));
        Assert.False(json.ContainsKey("packages"));
        var strings = Strings(json).ToList();
        Assert.NotEmpty(strings);
        foreach (var value in strings)
        {
            Assert.False(Path.IsPathRooted(value) && !value.Contains(":/"), value);
            Assert.DoesNotContain(":\\", value);
            Assert.DoesNotContain(_temp.Path, value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\'), value, StringComparison.OrdinalIgnoreCase);
        }

        var inputs = json["inputs"]!.AsArray().Select(n => (string)n!).ToList();
        Assert.Equal(Scene, inputs[0]);
        Assert.Matches("^torsoDiffuse_[0-9a-f]{6}\\.png$", inputs[1]);
        Assert.Matches("^limbsDiffuse_[0-9a-f]{6}\\.png$", inputs[3]);
        Assert.Equal("Other.Skin.latest:/Custom/Atom/Person/Textures/Other/Set/faceN.png", inputs[4]);
        Assert.Equal("Other.Skin.2.var", (string)json["resolvedInputs"]![4]!["package"]!);

        // ...while the run's own copy at the top of the staging folder records where everything was.
        var runCopy = result.Files.Single(f => Path.GetDirectoryName(f.Path) == result.OutputFolder).Path;
        Assert.Contains(_temp.Path.Replace("\\", "\\\\"), File.ReadAllText(runCopy), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_plain_file_base_is_kept_with_the_look()
    {
        var scene = Path.Combine(_work, "MyScene.json");
        File.WriteAllText(scene, """{ "atoms" : [ { "id" : "Person", "type" : "Person", "storables" : [ { "id" : "skin", "Gloss" : "7" } ] } ] }""");
        var job = LookJobFile(scene);

        var result = _service.Generate(job, _temp.Path);
        var kept = JobFile.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_") && f.Path.Contains("Textures")).Path);

        Assert.Matches("^source_[0-9a-f]{6}\\.json$", kept.Inputs[0]);
        Assert.Equal(File.ReadAllBytes(scene), File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(result.Files[0].Path)!, kept.Inputs[0])));
        var slots = Textures(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".vap")).Path));
        Assert.StartsWith("Custom/Atom/Person/Textures/VarManager/", (string)slots["torsoDiffuseUrl"]); // a textures storable is added
    }

    // --- bad jobs -----------------------------------------------------------------------------

    [Theory]
    [InlineData("torsoDiffuse,torsoNormal,limbsDiffuse", "map input")]
    [InlineData("torsoDiffuse,torsoNormal,limbsDiffuse,chestDiffuse", "isn't a texture slot")]
    [InlineData("torsoDiffuse,torsoDiffuseUrl,limbsDiffuse,faceNormal", "twice")]
    public void Bad_slots_are_refused(string slots, string message)
    {
        var job = LookJobFile();
        job.Parameters["slots"] = slots;

        var ex = Assert.Throws<JobException>(() => _service.Generate(job, _temp.Path));
        Assert.Contains(message, ex.Message);
    }

    [Theory]
    [InlineData("creator", "..")]
    [InlineData("look", "a/b")]
    [InlineData("look", "")]
    public void Bad_names_are_refused(string parameter, string value)
    {
        var job = LookJobFile();
        job.Parameters[parameter] = value;

        Assert.ThrowsAny<JobException>(() => _service.Generate(job, _temp.Path));
        Assert.False(Directory.Exists(VamCustom));
    }

    [Fact]
    public void A_missing_atom_is_refused()
    {
        var job = LookJobFile();
        job.Parameters["atom"] = "Nobody";

        var ex = Assert.Throws<JobException>(() => _service.Generate(job, _temp.Path));
        Assert.Contains("Person#2", ex.Message);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/../b")]
    [InlineData("C:/x")]
    [InlineData("x/Creator.Package.1.var")]
    public void Output_subfolders_stay_inside_the_output_folder(string folder)
    {
        var job = new JobFile { Type = SubfolderProbe.TypeName, Output = Path.Combine(_roots.Staging, "probe"), Parameters = new JsonObject { ["folder"] = folder } };
        var registry = new JobRegistry().Register(new SubfolderProbe());

        Assert.ThrowsAny<JobException>(() => _roots.Run(job, _temp.Path, registry));
    }

    // --- helpers ------------------------------------------------------------------------------

    /// <summary>The look's files of a run, VaM-relative path to the staged file (the run's own job copy left out).</summary>
    private static Dictionary<string, string> LookFiles(JobResult result) =>
        result.Files.Select(f => (Relative: Path.GetRelativePath(result.OutputFolder, f.Path).Replace('\\', '/'), f.Path))
            .Where(f => f.Relative.Contains('/'))
            .ToDictionary(f => f.Relative, f => f.Path);

    private static Dictionary<string, object> Textures(string presetText)
    {
        var preset = (Dictionary<string, object>)JsonLite.Parse(presetText);
        return ((List<object>)preset["storables"]).OfType<Dictionary<string, object>>()
            .Single(s => (string)s["id"] == "textures");
    }

    private static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => Strings(p.Value)),
        JsonArray a => a.SelectMany(Strings),
        JsonValue v when v.TryGetValue<string>(out var s) => [s],
        _ => [],
    };

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Nothing in this test goes to the Recycle Bin.");
    }
}

/// <summary>Writes one file through <see cref="JobOutputWriter.In"/>, for the subfolder checks.</summary>
internal sealed class SubfolderProbe : IJobHandler
{
    public const string TypeName = "subfolder-probe";

    public string Type => TypeName;

    public void Run(JobContext context) =>
        context.Output.In(context.Parameters.GetString("folder", "")!).Write("probe", ".txt", [1]);
}
