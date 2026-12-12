using System.Security.Cryptography;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Fixtures;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-6: map slots set to loose files picked anywhere on disk (temp files only), a folder as the whole
/// set, problem lines for files that are gone or unreadable, and history re-runs of moved files.
/// </summary>
public class LooseMapFilesTests : IDisposable
{
    private readonly TempDirectory _outside = new();
    private readonly List<StudioFixture> _fixtures = [];
    private readonly Queue<string?> _files = new();
    private readonly Queue<string?> _folders = new();

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
        _outside.Dispose();
    }

    private StudioFixture Fixture(JobRegistry? registry = null, StudioWork? work = null)
    {
        var fixture = new StudioFixture(registry: registry, work: work, pickFile: (_, _) => _files.Count > 0 ? _files.Dequeue() : null, pickFolder: _ => _folders.Count > 0 ? _folders.Dequeue() : null);
        _fixtures.Add(fixture);
        return fixture;
    }

    /// <summary>Writes a file outside the VaM folder structure (its own temp folder) and returns its path.</summary>
    private string Outside(string name, byte[] bytes, string folder = "Loose maps")
    {
        var dir = Directory.CreateDirectory(_outside.Combine(folder)).FullName;
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// Stands in for the clean job (the synthetic figure has no nipples for its landmarks): decodes
    /// every image input the way the real jobs do and writes one file, so a run reads the loose file.
    /// </summary>
    private sealed class ReadingJob : IJobHandler
    {
        public string Type => CleanupTabViewModel.CleanJobType;

        public List<int> Widths { get; } = [];

        public void Run(JobContext context)
        {
            foreach (var input in context.Inputs.Where(i => i.Source.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
            {
                using var stream = input.OpenRead();
                Widths.Add(ImageIO.Load(stream).Image.Width);
            }
            context.Output.Write("face_clean_overlay", ".png", StudioFixture.Grey(8, 0.5f));
        }
    }

    /// <summary>
    /// Inline work that, while <see cref="Gated"/>, holds each piece of work until the test releases it,
    /// in order, so refreshes and folder reads can overlap the way they do on the thread pool.
    /// </summary>
    private sealed class GatedWork : StudioWork
    {
        private readonly Queue<TaskCompletionSource> _held = new();

        public bool Gated { get; set; }

        public int Held => _held.Count;

        public override async Task<T> Run<T>(Func<T> work)
        {
            if (Gated)
            {
                var gate = new TaskCompletionSource();
                _held.Enqueue(gate);
                await gate.Task.WaitAsync(TextureStudioRunTests.Limit);
            }
            return work();
        }

        public void ReleaseNext() => _held.Dequeue().SetResult();
    }

    private static LooseSlotViewModel Slot(LooseMapsViewModel maps, string zone, string map) =>
        maps.Rows.Single(r => r.Zone == zone).Slots.Single(s => s.Map == map);

    [Fact]
    public void A_slot_picked_with_the_file_dialog_goes_into_the_job_with_its_full_path_and_shows_as_loose()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        var file = Outside("my face.png", StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 11));
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        Assert.True(tab.CanBuild);

        _files.Enqueue(file);
        Slot(studio.LookMaps, "face", "diffuse").PickCommand.Execute(null);

        Assert.True(tab.CanBuild, tab.ProblemsText);
        Assert.Contains(file, tab.Job!.Inputs);
        Assert.Contains(file.Replace("\\", "\\\\"), tab.JobJson);
        var row = tab.Sources.Single(r => r.Detail == file);
        Assert.True(row.IsLoose);
        Assert.Contains("loose file", row.Value);
        Assert.Contains($"{StudioFixture.Size} px", row.Value);
        var slot = Slot(studio.LookMaps, "face", "diffuse");
        Assert.True(slot.IsLoose);
        Assert.Equal("my face.png", slot.Text);
        // The other slots still show the look's own maps.
        Assert.False(Slot(studio.LookMaps, "face", "normal").IsLoose);
        Assert.Equal("faceN.png", Slot(studio.LookMaps, "face", "normal").Text);

        // x puts the slot back to the look's map.
        slot.ClearCommand.Execute(null);
        Assert.DoesNotContain(file, tab.Job!.Inputs);
        Assert.False(slot.IsLoose);
        Assert.Equal("faceD.png", slot.Text);
    }

    [Fact]
    public void Every_tab_that_takes_maps_shows_the_cards_and_Convert_does_not()
    {
        var studio = Fixture().Studio;
        Assert.Same(studio.LookMaps, studio.BodySwap.LookMaps);
        Assert.Same(studio.BodyMaps, studio.BodySwap.BodyMaps);
        Assert.Same(studio.LookMaps, studio.Cleanup.LookMaps);
        Assert.Null(studio.Cleanup.BodyMaps);
        Assert.Same(studio.LookMaps, studio.Brows.LookMaps);
        Assert.Null(studio.Brows.BodyMaps);
        Assert.Null(studio.Convert.LookMaps);
        Assert.Null(studio.Convert.BodyMaps);
        Assert.Equal(4, studio.LookMaps.Rows.Count);
        Assert.All(studio.LookMaps.Rows, r => Assert.Equal(["diffuse", "specular", "gloss", "normal"], r.Slots.Select(s => s.Map)));
    }

    [Fact]
    public void Body_swap_takes_loose_files_for_the_body_set_and_Brows_for_the_face_normal()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        var torso = Outside("Body_Diffuse.png", StudioFixture.Skin(StudioFixture.Size, 0.7f, 0.5f, 0.4f, 12));
        var tab = TextureStudioJobTests.Arrange(fixture, "body-swap", "both");
        studio.BodyMaps.SetFile("torso", "diffuse", torso);
        Assert.True(tab.CanBuild, tab.ProblemsText);
        Assert.Contains(torso, tab.Job!.Inputs);
        Assert.True(tab.Sources.Single(r => r.Detail == torso).IsLoose);

        var normal = Outside("face normal.png", StudioFixture.FlatNormal(StudioFixture.Size));
        var brows = TextureStudioJobTests.Arrange(fixture, "brows", BrowsTabViewModel.Remove);
        studio.LookMaps.SetFile("face", "normal", normal);
        Assert.True(brows.CanBuild, brows.ProblemsText);
        Assert.Equal(normal, brows.Job!.Inputs[3]);
    }

    [Fact]
    public async Task A_folder_Convert_wrote_fills_the_slots_from_its_record_whatever_the_names_say()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        var face = Outside("AnnHeadA_000001.png", StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 13), "Converted");
        Outside("BeaHeadA_000002.png", StudioFixture.Skin(StudioFixture.Size, 0.7f, 0.5f, 0.4f, 14), "Converted");
        Outside("PairHeadB_N_000003.png", StudioFixture.FlatNormal(StudioFixture.Size), "Converted");
        Outside("PairTorsoA_000004.png", StudioFixture.Skin(64, 0.8f, 0.6f, 0.5f, 15), "Converted");
        ConvertRecordMap Map(string tile, string map, string file) => new(tile, map, file, []);
        ConvertRecordSet Set(string name) => new(name, ConvertRecord.Skin, [Map("face", "diffuse", name == "Ann" ? "AnnHeadA_000001.png" : "BeaHeadA_000002.png"),
            Map("face", "normal", "PairHeadB_N_000003.png"), Map("torso", "diffuse", "PairTorsoA_000004.png")]);
        Outside("pair_outputs_0a1b2c.json", System.Text.Encoding.UTF8.GetBytes(new ConvertRecord([Set("Ann"), Set("Bea")]).ToJson()), "Converted");
        TextureStudioJobTests.Arrange(fixture, "brows", BrowsTabViewModel.Remove);

        _folders.Enqueue(Path.GetDirectoryName(face));
        studio.LookMaps.PickFolderCommand.Execute(null);
        await studio.Brows.Pending.WaitAsync(TextureStudioRunTests.Limit);

        Assert.Equal(["face diffuse", "face normal", "torso diffuse"], studio.LookMaps.Files.Select(f => $"{f.Zone} {f.Map}"));
        Assert.Equal(face, studio.Brows.Job!.Inputs[2]);
        Assert.Contains("what Convert wrote them as", studio.LookMaps.Notice);
        Assert.StartsWith("This folder holds 2 skins (Ann, Bea). Ann's maps are used; change the face with … next to Face.", studio.LookMaps.Notice);

        // A damaged record: one plain line, and the maps on screen stay.
        Outside("AnnHeadA_000001.png", [1], "Damaged");
        var damaged = Outside("pair_outputs_0a1b2c.json", "{"u8.ToArray(), "Damaged");
        _folders.Enqueue(Path.GetDirectoryName(damaged));
        studio.LookMaps.PickFolderCommand.Execute(null);
        Assert.Equal(ConvertRecord.UnreadableText + " Nothing changed.", studio.LookMaps.Notice);
        Assert.Equal(3, studio.LookMaps.Files.Count);
    }

    [Fact]
    public async Task A_folder_is_the_whole_set_by_file_name_and_slots_can_be_changed_by_hand()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        var face = Outside("FaceD.png", StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 13), "My skin");
        var normal = Outside("face_normal.png", StudioFixture.FlatNormal(StudioFixture.Size), "My skin");
        Outside("TorsoD.jpg", StudioFixture.Skin(64, 0.8f, 0.6f, 0.5f, 14), "My skin");
        Outside("LimbsD.tga", [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0, 1, 2, 3], "My skin");
        Outside("readme.txt", "notes"u8.ToArray(), "My skin");
        TextureStudioJobTests.Arrange(fixture, "brows", BrowsTabViewModel.Remove);
        Assert.NotNull(studio.Looks.Selected);

        _folders.Enqueue(Path.GetDirectoryName(face));
        // The studio's work runs inline here, so the command has finished when Execute returns.
        studio.LookMaps.PickFolderCommand.Execute(null);
        await studio.Brows.Pending.WaitAsync(TextureStudioRunTests.Limit);

        // The folder replaces the picked look; the TGA is named as skipped.
        Assert.Null(studio.Looks.Selected);
        Assert.Equal(Path.GetDirectoryName(face), studio.LookMaps.Folder);
        Assert.Equal(["face diffuse", "face normal", "torso diffuse"], studio.LookMaps.Files.Select(f => $"{f.Zone} {f.Map}"));
        Assert.Contains("LimbsD.tga", studio.LookMaps.Notice);
        Assert.Equal("My skin (loose files)", studio.Look!.Label);
        Assert.StartsWith("loose:", studio.Look.Key);
        Assert.True(studio.Brows.CanBuild, studio.Brows.ProblemsText);
        Assert.Equal([face, normal], studio.Brows.Job!.Inputs.Skip(2));

        // By hand: another face normal.
        var other = Outside("other normal.png", StudioFixture.FlatNormal(StudioFixture.Size));
        _files.Enqueue(other);
        Slot(studio.LookMaps, "face", "normal").PickCommand.Execute(null);
        Assert.Equal(other, studio.Brows.Job!.Inputs[3]);

        // Picking a look from the library again drops the folder set.
        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Hana");
        Assert.False(studio.LookMaps.HasLoose);
        Assert.Null(studio.LookMaps.Folder);
        Assert.Equal("Hana", studio.Look!.Label);
    }

    [Fact]
    public async Task Hand_picked_files_stay_through_a_reload_and_go_when_another_look_is_picked()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        fixture.PickBoth();
        var file = Outside("faceD.png", StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 15));
        studio.LookMaps.SetFile("face", "diffuse", file);

        await studio.ReloadAsync().WaitAsync(TextureStudioRunTests.Limit);
        Assert.Equal(file, studio.LookMaps.FileFor("face", "diffuse"));

        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Tan");
        Assert.False(studio.LookMaps.HasLoose);
    }

    [Fact]
    public void A_missing_unreadable_or_TGA_file_is_a_problem_line_and_Run_is_off()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");

        var gone = _outside.Combine("nowhere", "faceD.png");
        studio.LookMaps.SetFile("face", "diffuse", gone);
        Assert.False(tab.CanBuild);
        Assert.False(tab.RunCommand.CanExecute(null));
        Assert.Contains("The look's face diffuse file", tab.ProblemsText);
        Assert.Contains("missing", tab.ProblemsText);
        Assert.True(tab.Sources.Single(r => r.Detail == gone).IsMissing);

        var broken = Outside("broken.png", "not an image at all, just text"u8.ToArray());
        studio.LookMaps.SetFile("face", "diffuse", broken);
        Assert.False(tab.CanBuild);
        Assert.Contains("can't be read as an image", tab.ProblemsText);

        var tga = Outside("faceD.tga", [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0, 1, 2, 3]);
        studio.LookMaps.SetFile("face", "diffuse", tga);
        Assert.False(tab.CanBuild);
        Assert.Contains("TGA", tab.ProblemsText);

        // A bad file in a slot this job doesn't read doesn't block it.
        studio.LookMaps.ClearAll();
        studio.LookMaps.SetFile("genitals", "gloss", gone);
        Assert.True(tab.CanBuild, tab.ProblemsText);
    }

    [Fact]
    public void Sizes_come_from_the_loose_file_so_mismatched_maps_are_caught()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        var tab = TextureStudioJobTests.Arrange(fixture, "brows", BrowsTabViewModel.Remove);
        var small = Outside("faceN.png", StudioFixture.FlatNormal(128));

        studio.LookMaps.SetFile("face", "normal", small);

        Assert.False(tab.CanBuild);
        Assert.Contains("must be one size", tab.ProblemsText);
        Assert.Contains("128 px", tab.Sources.Single(r => r.Detail == small).Value);
    }

    [Fact]
    public async Task A_run_only_reads_the_loose_file_and_a_history_rerun_after_it_moved_says_so()
    {
        var job = new ReadingJob();
        var fixture = Fixture(new JobRegistry().Register(job));
        var studio = fixture.Studio;
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        var file = Outside("faceD.png", StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 16));
        var before = SHA256.HashData(File.ReadAllBytes(file));
        var written = File.GetLastWriteTimeUtc(file);
        studio.LookMaps.SetFile("face", "diffuse", file);
        Assert.True(tab.CanBuild, tab.ProblemsText);

        await tab.RunAsync().WaitAsync(TextureStudioRunTests.Limit);

        Assert.False(tab.RunFailed, tab.RunStatus);
        // The loose diffuse and the look's face normal, specular and gloss (Cleanup cleans every map of the tile).
        Assert.Equal(Enumerable.Repeat(StudioFixture.Size, 4), job.Widths);
        Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(file)));
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        Assert.Equal(["faceD.png"], Directory.GetFiles(Path.GetDirectoryName(file)!).Select(Path.GetFileName));
        var item = Assert.Single(tab.History);
        Assert.False(item.HasMissing);
        Assert.True(item.RerunCommand.CanExecute(null));

        // The loose file is moved away: the entry says so, and Re-run is off.
        File.Move(file, file + ".moved");
        tab.Refresh();
        await tab.Pending.WaitAsync(TextureStudioRunTests.Limit);
        item = Assert.Single(tab.History);
        Assert.True(item.HasMissing);
        Assert.Contains(file, item.MissingText);
        Assert.Contains("moved", item.MissingText);
        Assert.False(item.RerunCommand.CanExecute(null));
        await tab.RerunAsync(item).WaitAsync(TextureStudioRunTests.Limit);
        Assert.True(tab.RunFailed);
        Assert.Equal(item.MissingText, tab.RunStatus);
        Assert.Single(tab.History);
    }

    [Fact]
    public void Loose_only_slots_without_a_picked_look_make_a_set_named_after_their_folder()
    {
        var studio = Fixture().Studio;
        studio.SelectedTab = studio.Cleanup;
        var file = Outside("Face.png", StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 17), "Downloads");

        studio.LookMaps.SetFile("face", "diffuse", file);

        Assert.Null(studio.Looks.Selected);
        Assert.Equal("Downloads (loose files)", studio.Look!.Label);
        Assert.True(studio.Cleanup.CanBuild, studio.Cleanup.ProblemsText);
        Assert.Equal(TextureSetKind.Folder, studio.Look.Kind);
    }

    [Fact]
    public async Task A_refresh_that_started_before_a_size_was_stored_is_built_again_with_it()
    {
        var work = new GatedWork();
        var fixture = Fixture(work: work);
        var studio = fixture.Studio;
        var tab = TextureStudioJobTests.Arrange(fixture, "brows", BrowsTabViewModel.Remove);
        var small = Outside("faceN.png", StudioFixture.FlatNormal(128));

        work.Gated = true;
        studio.LookMaps.SetFile("face", "normal", small); // refresh A, held before its check
        tab.Refresh();                                    // refresh B, planned without the size too
        Assert.Equal(2, work.Held);
        work.ReleaseNext();                               // A stores the size, but B has superseded it
        work.Gated = false;
        work.ReleaseNext();                               // B: its plan had no size, so it builds again
        await tab.Pending.WaitAsync(TextureStudioRunTests.Limit);

        Assert.Contains("128 px", tab.Sources.Single(r => r.Detail == small).Value);
        Assert.Contains("must be one size", tab.ProblemsText);
        Assert.False(tab.CanBuild);
    }

    [Fact]
    public async Task A_set_picked_while_a_folder_is_read_wins_and_a_folder_without_maps_changes_nothing()
    {
        var work = new GatedWork();
        var fixture = Fixture(work: work);
        var studio = fixture.Studio;
        var face = Outside("FaceD.png", StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 18), "Slow folder");
        TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        studio.Looks.Selected = null;

        work.Gated = true;
        var reading = studio.LookMaps.UseFolderAsync(Path.GetDirectoryName(face)!);
        work.Gated = false;
        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Tan");
        work.ReleaseNext();
        await reading.WaitAsync(TextureStudioRunTests.Limit);

        Assert.Equal("Tan", studio.Looks.Selected?.Label);
        Assert.False(studio.LookMaps.HasLoose);
        Assert.Contains("wasn't used", studio.LookMaps.Notice);

        // A folder with no skin maps keeps the look as it is.
        Outside("readme.txt", "notes"u8.ToArray(), "Empty folder");
        Outside("LimbsD.tga", [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 0, 24, 0, 1, 2, 3], "Empty folder");
        await studio.LookMaps.UseFolderAsync(_outside.Combine("Empty folder")).WaitAsync(TextureStudioRunTests.Limit);

        Assert.Equal("Tan", studio.Looks.Selected?.Label);
        Assert.Equal("Tan", studio.Look!.Label);
        Assert.False(studio.LookMaps.HasLoose);
        Assert.Contains("nothing changed", studio.LookMaps.Notice);
        Assert.Contains("LimbsD.tga", studio.LookMaps.Notice);
    }

    [Fact]
    public void A_broken_file_in_both_sets_marks_every_row_that_reads_it()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        var tab = TextureStudioJobTests.Arrange(fixture, "body-swap", "tone");
        var gone = _outside.Combine("nowhere", "torsoD.png");

        studio.LookMaps.SetFile("torso", "diffuse", gone);
        studio.BodyMaps.SetFile("torso", "diffuse", gone);

        Assert.False(tab.CanBuild);
        Assert.Equal(2, tab.Sources.Count(r => r.Detail == gone && r.IsMissing));
        Assert.Single(tab.Problems, p => p.Contains(gone));
    }
}
