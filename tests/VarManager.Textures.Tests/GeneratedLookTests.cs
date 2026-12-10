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
    public void A_look_from_a_partial_conversion_sets_only_the_converted_zone()
    {
        // T11-10: a skin with only a face map converts the face tile alone; its look carries that map and nothing else.
        var face = Path.Combine(_work, "converted_face_D.png");
        ImageIO.SavePng(JobTests.Gradient(16, 16, 3), face);
        var job = LookJob.Create(Scene, Creator, "Face Only", [new("faceDiffuse", face)], atom: "Person");

        var staged = _service.Stage(_service.Generate(job, _temp.Path));
        _queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(3, staged.Staged.Count); // the face map, the job, the preset
        var preset = Directory.GetFiles(Path.Combine(_vam, "Custom", "Atom", "Person", "Appearance", "VarManager", Creator, "Face Only"), "*.vap").Single();
        var slots = Textures(File.ReadAllText(preset));
        Assert.StartsWith($"Custom/Atom/Person/Textures/VarManager/{Creator}/Face Only/faceDiffuse_", (string)slots["faceDiffuseUrl"]);
        // Every other slot keeps what the base had: nothing of this look's points at another zone.
        Assert.Equal(["faceDiffuseUrl"], slots.Where(kv => kv.Value is string v && v.Contains("/VarManager/", StringComparison.Ordinal)).Select(kv => kv.Key));
        Assert.DoesNotContain(staged.Staged, s => s.Contains("torso", StringComparison.OrdinalIgnoreCase));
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

        Assert.Equal(0, Program.Main(["look", jobPath, "--data", _data, "--vam", _vam, "--stage", "--force"]));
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
    [InlineData("look", "CON")]
    [InlineData("creator", "nul.txt")]
    [InlineData("look", "Com1")]
    [InlineData("look", "lpt9.vap")]
    [InlineData("creator", "AUX ")]
    [InlineData("look", "1234567890123456789012345678901234567890X")] // 41 characters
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

    [Theory]
    [InlineData("Console")]
    [InlineData("CONNOR")]
    [InlineData("Com10")]
    [InlineData("1234567890123456789012345678901234567890")] // 40 characters
    public void Names_that_only_look_like_reserved_ones_are_fine(string name) =>
        Assert.Equal(name, LookNames.Check(name, "look"));

    // --- stager safety ---------------------------------------------------------------------------

    [Fact]
    public void A_different_file_at_a_VaM_destination_is_refused_and_nothing_is_staged()
    {
        var result = _service.Generate(LookJobFile(), _temp.Path);
        var map = LookFiles(result).Keys.First(k => k.EndsWith(".png"));
        var destination = Path.Combine(_vam, map);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllBytes(destination, [1, 2, 3]);

        var ex = Assert.Throws<JobRefusedException>(() => _service.Stage(result));

        Assert.Contains("different content", ex.Message);
        Assert.Empty(_queue.Entries);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(destination));
    }

    [Theory]
    [InlineData("Custom/Atom/Person/Textures/Other/x.png")] // elsewhere in VaM's Custom folder
    [InlineData("Custom/Atom/Person/Morphs/VarManager/Tester/x.vmi")]
    [InlineData("Saves/scene/x.json")]
    [InlineData("Custom/Atom/Person/Textures/VarManager")] // the root itself, not a file under it
    [InlineData("../outside/Custom/Atom/Person/Textures/VarManager/Tester/Look/x.png")] // outside the run's folder
    public void A_forged_run_file_outside_the_look_folders_is_refused(string relative)
    {
        var output = Path.Combine(_roots.Staging, "forged");
        var file = Path.GetFullPath(Path.Combine(output, relative.Replace('/', Path.DirectorySeparatorChar)));
        var forged = new JobResult(new JobFile { Type = LookJob.TypeName }, output, [new JobOutputFile(file, true)]);

        var ex = Assert.Throws<JobRefusedException>(() => _service.Stage(forged));

        Assert.Contains("generated looks only go to", ex.Message);
        Assert.Empty(_queue.Entries);
    }

    [Fact]
    public void A_VaM_path_of_260_characters_or_more_is_refused()
    {
        var result = _service.Generate(LookJobFile(), _temp.Path);
        var longest = LookFiles(result).Keys.Max(k => k.Length);
        var deepVam = Path.Combine(_temp.Path, new string('v', Math.Max(1, 262 - longest - _temp.Path.Length - 2)));

        var ex = Assert.Throws<JobRefusedException>(() => GeneratedLookStager.Stage(_queue, result, deepVam, _roots));

        Assert.Contains("characters", ex.Message);
        Assert.Contains("shorter", ex.Message);
        Assert.Empty(_queue.Entries);
    }

    // --- maps and presets -------------------------------------------------------------------------

    [Fact]
    public void A_JPEG_map_becomes_a_PNG_with_the_decoded_pixels()
    {
        var result = _service.Generate(LookJobFile(), _temp.Path);
        var png = LookFiles(result).Single(f => Path.GetFileName(f.Key).StartsWith("limbsDiffuse_")).Value;
        var bytes = File.ReadAllBytes(png);

        Assert.True(bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        var written = ImageIO.Load(png).Image;
        var decoded = ImageIO.Load(Path.Combine(_work, "limbs_D.jpg")).Image;
        Assert.Equal((decoded.Width, decoded.Height, decoded.Channels), (written.Width, written.Height, written.Channels));
        for (var c = 0; c < decoded.Channels; c++)
            Assert.Equal(decoded[c], written[c]);
    }

    [Fact]
    public void SELF_references_outside_the_textures_storable_of_a_package_preset_are_rewritten()
    {
        var preset = new JsonObject
        {
            ["setUnlistedParamsToDefault"] = "true",
            ["storables"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "geometry",
                    ["hair"] = new JsonArray { new JsonObject { ["id"] = "SELF:/Custom/Hair/Female/Kestrel/Bob/Bob.vam", ["internalId"] = "Bob" } },
                },
                new JsonObject { ["id"] = "Kestrel:BobMaterial", ["customTexture_MainTex"] = "SELF:/Custom/Hair/Female/Kestrel/Bob/bob.png" },
            },
        };
        new VarBuilder("Kestrel", "Bob", 4)
            .AddFile("Custom/Atom/Person/Appearance/Kestrel/Preset_Bob.vap", preset.ToJsonString())
            .Build(Path.Combine(_vam, "AddonPackages"));
        var job = LookJob.Create("Kestrel.Bob.latest:/Custom/Atom/Person/Appearance/Kestrel/Preset_Bob.vap", Creator, LookName,
            [new("torsoDiffuse", Path.Combine(_work, "torso_D.png"))]);

        var text = File.ReadAllText(_service.Generate(job, _temp.Path).Files.Single(f => f.Path.EndsWith(".vap")).Path);

        Assert.DoesNotContain("SELF:/", text);
        Assert.Contains("\"Kestrel.Bob.4:/Custom/Hair/Female/Kestrel/Bob/Bob.vam\"", text);
        Assert.Contains("\"Kestrel.Bob.4:/Custom/Hair/Female/Kestrel/Bob/bob.png\"", text);
    }

    // --- UV set and character (T8-3) -------------------------------------------------------------------

    [Fact]
    public void A_look_whose_source_names_a_character_is_unchanged()
    {
        var plain = LookJobFile();
        plain.Output = Path.Combine(_roots.Staging, "plain");
        var withUv = LookJob.Create(Scene, Creator, LookName,
        [
            new("torsoDiffuse", Path.Combine(_work, "torso_D.png")),
            new("torsoNormalUrl", Path.Combine(_work, "torso_N.png")),
            new("limbsDiffuse", Path.Combine(_work, "limbs_D.jpg")),
            new("faceNormal", "Other.Skin.latest:/Custom/Atom/Person/Textures/Other/Set/faceN.png"),
        ], atom: "Person", uvSet: "Base Female", character: "Lexi");
        withUv.Output = Path.Combine(_roots.Staging, "uv");

        var before = _service.Generate(plain, _temp.Path);
        var after = _service.Generate(withUv, _temp.Path);

        var presetBefore = File.ReadAllText(before.Files.Single(f => f.Path.EndsWith(".vap")).Path);
        var presetAfter = File.ReadAllText(after.Files.Single(f => f.Path.EndsWith(".vap")).Path);
        Assert.Equal(presetBefore, presetAfter); // the scene's "Female 1" stays
        Assert.Contains("\"character\" : \"Female 1\"", presetAfter);
        Assert.Contains("kept Female 1", File.ReadAllText(after.Files.Single(f => Path.GetFileName(f.Path).StartsWith("look-log_")).Path));
    }

    [Fact]
    public void The_kept_job_records_the_UV_set_for_the_plugin()
    {
        var job = LookJob.Create(Scene, Creator, LookName, [new("torsoDiffuse", Path.Combine(_work, "torso_D.png"))], atom: "Person", uvSet: " Base Female ");

        var result = _service.Generate(job, _temp.Path);

        var kept = result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_") && f.Path.Contains("Textures")).Path;
        var texture = Path.GetFileName(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("torsoDiffuse_")).Path);
        Assert.Equal("Base Female", LookUvSet.FromJob(File.ReadAllText(kept), texture));
        // The preset's texture path leads the plugin to that job file.
        var slots = Textures(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".vap")).Path));
        Assert.Equal(LookJob.TextureFolder(Creator, LookName), LookUvSet.GeneratedFolder((string)slots["torsoDiffuseUrl"]));
    }

    [Fact]
    public void A_preset_with_geometry_but_no_character_gets_the_character_the_map_knows()
    {
        var preset = new JsonObject
        {
            ["setUnlistedParamsToDefault"] = "true",
            ["storables"] = new JsonArray
            {
                new JsonObject { ["id"] = "geometry", ["morphs"] = new JsonArray { new JsonObject { ["name"] = "Nose", ["value"] = "0.5" } } },
                new JsonObject { ["id"] = "skin", ["Gloss"] = "6" },
            },
        };
        new VarBuilder("Kestrel", "Geo", 1)
            .AddFile("Custom/Atom/Person/Appearance/Kestrel/Preset_Geo.vap", preset.ToJsonString())
            .Build(Path.Combine(_vam, "AddonPackages"));
        var asked = new List<string>();
        var service = new GeneratedLookService(_roots, _queue, () => _vam, characterFor: uv => { asked.Add(uv); return uv == "Base Female" ? "Lexi" : null; });
        var job = LookJob.Create("Kestrel.Geo.latest:/Custom/Atom/Person/Appearance/Kestrel/Preset_Geo.vap", Creator, LookName,
            [new("torsoDiffuse", Path.Combine(_work, "torso_D.png"))], uvSet: "Base Female");

        var result = service.Generate(job, _temp.Path);

        Assert.Equal(["Base Female"], asked);
        var geometry = Storable(File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".vap")).Path), "geometry");
        Assert.Equal("Lexi", geometry["character"]);
        Assert.Single((List<object>)geometry["morphs"]); // the rest of the geometry is kept
        // The choice is in the kept job, so running it again gives the same preset on any machine.
        var kept = JobFile.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_") && f.Path.Contains("Textures")).Path);
        Assert.Equal("Lexi", (string)kept.Parameters["character"]!);
        Assert.Equal("Base Female", (string)kept.Parameters["uvSet"]!);
    }

    [Fact]
    public void A_preset_without_geometry_gets_no_character()
    {
        var service = new GeneratedLookService(_roots, _queue, () => _vam, characterFor: _ => "Lexi");
        var job = LookJob.Create("Kestrel.Hana.3:/Custom/Atom/Person/Appearance/Kestrel/Preset_Hana.vap", Creator, LookName,
            [new("torsoDiffuse", Path.Combine(_work, "torso_D.png"))], uvSet: "Base Female");

        var result = service.Generate(job, _temp.Path);

        var text = File.ReadAllText(result.Files.Single(f => f.Path.EndsWith(".vap")).Path);
        Assert.DoesNotContain("geometry", text);
        Assert.DoesNotContain("\"character\"", text);
        Assert.Contains("no geometry storable", File.ReadAllText(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("look-log_")).Path));
    }

    [Fact]
    public void A_job_without_a_UV_set_or_with_a_character_isnt_given_one()
    {
        var asked = 0;
        var service = new GeneratedLookService(_roots, _queue, () => _vam, characterFor: _ => { asked++; return "Lexi"; });

        var plain = LookJobFile();
        plain.Output = Path.Combine(_roots.Staging, "plain");
        service.Generate(plain, _temp.Path);
        var chosen = LookJob.Create(Scene, Creator, LookName, [new("torsoDiffuse", Path.Combine(_work, "torso_D.png"))], atom: "Person", uvSet: "Base Female", character: "Kayla");
        var result = service.Generate(chosen, _temp.Path);

        Assert.Equal(0, asked);
        var kept = JobFile.Load(result.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_") && f.Path.Contains("Textures")).Path);
        Assert.Equal("Kayla", (string)kept.Parameters["character"]!);
    }

    // --- loose presets and scenes with relative texture paths ------------------------------------------

    [Fact]
    public void A_loose_scene_in_VaM_gets_VaM_relative_texture_paths_and_reruns_identically()
    {
        var folder = Path.Combine(_vam, "Saves", "scene", "Mine");
        Directory.CreateDirectory(folder);
        var scene = Path.Combine(folder, "Look.json");
        File.WriteAllText(scene, """{ "atoms" : [ { "id" : "Person", "type" : "Person", "storables" : [ { "id" : "textures", "faceDiffuseUrl" : "tex/faceD.png", "torsoSpecularUrl" : "../../../Custom/Atom/Person/Textures/Mine/torsoS.png", "genitalsDiffuseUrl" : "Custom/Atom/Person/Textures/Mine/g.png" } ] } ] }""");

        var first = _service.Generate(LookJobFile(scene), _temp.Path);

        var slots = Textures(File.ReadAllText(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("Preset_")).Path));
        Assert.Equal("Saves/scene/Mine/tex/faceD.png", slots["faceDiffuseUrl"]);
        Assert.Equal("Custom/Atom/Person/Textures/Mine/torsoS.png", slots["torsoSpecularUrl"]);
        Assert.Equal("Custom/Atom/Person/Textures/Mine/g.png", slots["genitalsDiffuseUrl"]); // already VaM-relative: kept

        // The kept job uses the resolved preset, not the scene, and no atom; running it again changes nothing.
        var keptPath = first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("job_") && f.Path.Contains("Textures")).Path;
        var kept = JobFile.Load(keptPath);
        Assert.Matches("^source_[0-9a-f]{6}\\.vap$", kept.Inputs[0]);
        Assert.False(kept.Parameters.ContainsKey("atom"));
        kept.Output = Path.Combine(_roots.Staging, "rerun-loose");
        var again = LookFiles(_service.Generate(kept, Path.GetDirectoryName(keptPath)!));
        var before = LookFiles(first);
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), again.Keys.Order(StringComparer.Ordinal));
        foreach (var key in before.Keys)
            Assert.Equal(File.ReadAllBytes(before[key]), File.ReadAllBytes(again[key]));
    }

    [Fact]
    public void A_loose_relative_texture_outside_the_VaM_folder_is_refused()
    {
        var folder = Path.Combine(_vam, "Custom", "Atom", "Person", "Appearance", "Mine");
        Directory.CreateDirectory(folder);
        var preset = Path.Combine(folder, "Preset_Mine.vap");
        File.WriteAllText(preset, """{ "storables" : [ { "id" : "textures", "faceDiffuseUrl" : "../../../../../../elsewhere/faceD.png" } ] }""");
        var job = LookJobFile(preset);
        job.Parameters.Remove("atom");

        var ex = Assert.Throws<JobException>(() => _service.Generate(job, _temp.Path));
        Assert.Contains("isn't under the VaM folder", ex.Message);
    }

    [Fact]
    public void A_loose_file_with_relative_textures_outside_any_VaM_folder_is_refused()
    {
        var preset = Path.Combine(_work, "Preset_Loose.vap");
        File.WriteAllText(preset, """{ "storables" : [ { "id" : "textures", "torsoDiffuseUrl" : "torsoD.jpg" } ] }""");
        var job = LookJobFile(preset);
        job.Parameters.Remove("atom");

        var ex = Assert.Throws<JobException>(() => _service.Generate(job, _temp.Path));
        Assert.Contains("isn't inside a VaM folder", ex.Message);
    }

    // --- vmtex look safety ---------------------------------------------------------------------------

    [Fact]
    public void Vmtex_look_stage_refuses_while_Var_Manager_runs_unless_forced()
    {
        var jobPath = _temp.File("look-running.json");
        LookJobFile().Save(jobPath);
        var original = Program.IsVarManagerRunning;
        try
        {
            Program.IsVarManagerRunning = () => true;
            Assert.Equal(Program.ExitRefused, Program.Main(["look", jobPath, "--data", _data, "--vam", _vam, "--stage"]));
            Assert.False(Directory.Exists(_roots.Staging)); // refused before anything ran
            Assert.False(File.Exists(Path.Combine(_data, PendingQueue.FileName)));

            Assert.Equal(0, Program.Main(["look", jobPath, "--data", _data, "--vam", _vam])); // no --stage: no queue to protect
            Assert.Equal(0, Program.Main(["look", jobPath, "--data", _data, "--vam", _vam, "--stage", "--force"]));
            Assert.True(File.Exists(Path.Combine(_data, PendingQueue.FileName)));
        }
        finally
        {
            Program.IsVarManagerRunning = original;
        }
    }

    [Fact]
    public void Vmtex_look_has_no_development_root_unless_one_is_named()
    {
        var jobPath = _temp.File("look-dev.json");
        LookJobFile().Save(jobPath);
        var devOut = _temp.File("devout");

        Assert.Equal(Program.ExitRefused, Program.Main(["look", jobPath, "--data", _data, "--vam", _vam, "--out", Path.Combine(devOut, "look")]));
        Assert.False(Directory.Exists(devOut));
        Assert.Equal(0, Program.Main(["look", jobPath, "--data", _data, "--vam", _vam, "--out", Path.Combine(devOut, "look"), "--dev-out", devOut]));
        Assert.True(Directory.Exists(Path.Combine(devOut, "look")));
    }

    // --- helpers ------------------------------------------------------------------------------

    /// <summary>The look's files of a run, VaM-relative path to the staged file (the run's own job copy left out).</summary>
    private static Dictionary<string, string> LookFiles(JobResult result) =>
        result.Files.Select(f => (Relative: Path.GetRelativePath(result.OutputFolder, f.Path).Replace('\\', '/'), f.Path))
            .Where(f => f.Relative.Contains('/'))
            .ToDictionary(f => f.Relative, f => f.Path);

    private static Dictionary<string, object> Textures(string presetText) => Storable(presetText, "textures");

    private static Dictionary<string, object> Storable(string presetText, string id)
    {
        var preset = (Dictionary<string, object>)JsonLite.Parse(presetText);
        return ((List<object>)preset["storables"]).OfType<Dictionary<string, object>>()
            .Single(s => (string)s["id"] == id);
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
