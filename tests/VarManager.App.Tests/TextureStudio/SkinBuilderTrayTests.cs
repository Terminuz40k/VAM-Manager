using System.Text;
using VarManager.App.TextureStudio;
using VarManager.Core.Data;
using VarManager.Core.SkinBuilder;
using VarManager.Core.TextureSets;
using VarManager.Textures.Brows;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T13-2 acceptance: every tool can send to the Skin Builder tray (Convert, Body swap, Cleanup, Brows,
/// the genitals card, and merge layers and the set job through a job folder), a set arrives as one group,
/// and the tray survives a restart; missing files show as missing; a corrupt tray file never crashes.
/// </summary>
public class SkinBuilderTrayTests : IDisposable
{
    private static readonly TimeSpan Limit = TextureStudioRunTests.Limit;

    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    private StudioFixture Fixture(JobRegistry? registry = null, Func<string?, string?>? pickFolder = null, bool genitals = false, string? defaultDonor = null)
    {
        var fixture = new StudioFixture(registry: registry, pickFolder: pickFolder, genitals: genitals, defaultDonor: defaultDonor);
        _fixtures.Add(fixture);
        return fixture;
    }

    /// <summary>A small real PNG, so the tray's thumbnails decode.</summary>
    internal static byte[] Png(float r = 0.8f, float g = 0.6f, float b = 0.5f)
    {
        var image = new PlanarImage(16, 16, 3);
        Array.Fill(image[0], r);
        Array.Fill(image[1], g);
        Array.Fill(image[2], b);
        return ImageIO.EncodePng(image);
    }

    /// <summary>Stands in for a tab's job type: writes the named maps (and sheets) as small PNGs.</summary>
    internal sealed class FakeMaps(string type, params string[] names) : IJobHandler
    {
        public string Type => type;

        public void Run(JobContext context)
        {
            var shade = 0.3f;
            foreach (var name in names)
                context.Output.Write(name, ".png", Png(shade += 0.05f));
            context.Output.Write("report", ".json", Encoding.UTF8.GetBytes("{}"));
        }
    }

    public static TheoryData<string, string, string, string[], string[]> Tools => new()
    {
        // tab, variant, job type the tab runs, what the fake writes, the kinds that reach the tray.
        { "convert", "v4", "convert", ["V4 Skin_face_D", "V4 Skin_torso_N", "V4 Skin_review", "V4 Skin_review_N"], ["face-diffuse", "torso-normal"] },
        { "cleanup", "face", CleanupTabViewModel.CleanJobType, ["faceD_clean", "faceN_clean", "face_clean_overlay", "face_clean_edit"], ["face-diffuse", "face-normal"] },
        { "brows", BrowsTabViewModel.Remove, BrowRemoveJob.TypeName, ["faceN_nobrow", "face_brow_L", "face_brow_edit", "face_brow_alpha"], ["face-normal"] },
    };

    [Theory]
    [MemberData(nameof(Tools))]
    public async Task A_tools_run_sends_its_maps_to_the_tray_as_one_group(string tab, string variant, string type, string[] writes, string[] kinds)
    {
        var fixture = Fixture(new JobRegistry().Register(new FakeMaps(type, writes)));
        var view = TextureStudioJobTests.Arrange(fixture, tab, variant);
        Assert.False(view.SendToSkinBuilderCommand.CanExecute(null)); // nothing run yet

        await view.RunAsync().WaitAsync(Limit);
        Assert.False(view.RunFailed, view.RunStatus);
        Assert.True(view.SendToSkinBuilderCommand.CanExecute(null));
        view.SendToSkinBuilderCommand.Execute(null);

        var tray = fixture.Studio.SkinBuilder;
        var group = Assert.Single(tray.Groups);
        Assert.Equal(view.Key, group.Model.Tool);
        Assert.False(group.IsSet);
        Assert.Equal(kinds, group.Items.Select(i => i.Kind));
        Assert.All(group.Items, i => Assert.StartsWith(fixture.Paths.Roots.Staging, i.Path, StringComparison.OrdinalIgnoreCase));
        Assert.All(group.Items, i => Assert.False(i.IsMissing));
        // A short source: the look's (or the skin's) name, never a path.
        Assert.DoesNotContain('\\', group.Source);
        Assert.Equal(tab == "convert" ? fixture.Studio.Convert.OutputName : "Hana", group.Source);
        Assert.StartsWith($"Sent {kinds.Length} map", view.SendNotice);

        // Sent again: not twice in the tray.
        view.SendToSkinBuilderCommand.Execute(null);
        Assert.Single(tray.Groups);
        Assert.Contains("already in the Skin Builder tray", view.SendNotice);

        // The same run from the History list: the same files, so still one group.
        var item = view.History.First(h => h.Run.JobType == type);
        Assert.True(item.SendCommand.CanExecute(null));
        item.SendCommand.Execute(null);
        Assert.Single(tray.Groups);
    }

    [Fact]
    public async Task A_run_with_no_maps_has_nothing_to_send()
    {
        // Brows' Find writes outlines, masks and a record: no map.
        var fixture = Fixture(new JobRegistry().Register(new FakeMaps(BrowDetectJob.TypeName, "face_brow_density", "face_brow_L", "face_brow_overlay"))
            .Register(new FakeMaps(BrowFlowJob.TypeName, "face_brow_flow", "face_brow_flow_overlay")));
        var view = TextureStudioJobTests.Arrange(fixture, "brows", BrowsTabViewModel.Detect);

        await view.RunAsync().WaitAsync(Limit);

        Assert.True(view.HasRunOutputs);
        Assert.False(view.SendToSkinBuilderCommand.CanExecute(null));
        Assert.All(view.History, h => Assert.False(h.SendCommand.CanExecute(null)));
    }

    [Fact]
    public async Task Body_swap_sends_its_final_maps_named_by_its_report()
    {
        var fixture = Fixture(new JobRegistry().Register(new GenitalsStepTests.FakeBodySwap()));
        var view = TextureStudioJobTests.Arrange(fixture, "body-swap", "both");

        await view.RunAsync().WaitAsync(Limit);
        view.SendToSkinBuilderCommand.Execute(null);

        var group = Assert.Single(fixture.Studio.SkinBuilder.Groups);
        Assert.Equal(SkinTrayTools.BodySwap, group.Model.Tool);
        Assert.Equal("Body swap · Hana", group.Header);
        var item = Assert.Single(group.Items); // the strip sheet is not a map
        Assert.Equal("torso-diffuse", item.Kind);
        Assert.Equal("Torso D", item.KindLabel);
    }

    [Fact]
    public async Task The_genitals_card_sends_the_newest_torsos_tile()
    {
        var registry = new JobRegistry().Register(new GenitalsStepTests.FakeBodySwap()).Register(new GenitalsTileJob());
        var fixture = Fixture(registry, genitals: true, defaultDonor: GenitalDonorKeys.FemaleBase);
        var tab = (BodySwapTabViewModel)TextureStudioJobTests.Arrange(fixture, "body-swap", "both");
        var step = tab.Genitals!;
        await step.List.Pending.WaitAsync(Limit);
        Assert.False(step.SendCommand.CanExecute(null));

        await tab.RunAsync().WaitAsync(Limit);
        Assert.False(tab.RunFailed, tab.RunStatus);
        Assert.True(step.SendCommand.CanExecute(null), step.StatusText);
        step.SendCommand.Execute(null);

        var group = Assert.Single(fixture.Studio.SkinBuilder.Groups);
        Assert.Equal(SkinTrayTools.Genitals, group.Model.Tool);
        Assert.Equal("Genitals · Hana", group.Header);
        Assert.Contains(group.Items, i => i.Kind == "genitals-diffuse" && i.FileName.StartsWith("genitals_D_", StringComparison.Ordinal));
        Assert.All(group.Items, i => Assert.StartsWith("genitals-", i.Kind));
        Assert.True(step.HasSendNotice);

        // The tab's own Send takes the whole run: the torso and its genitals tile, in one group.
        tab.SendToSkinBuilderCommand.Execute(null);
        var whole = fixture.Studio.SkinBuilder.Groups[0];
        Assert.Contains(whole.Items, i => i.Kind == "torso-diffuse");
        Assert.Contains(whole.Items, i => i.Kind == "genitals-diffuse");
    }

    /// <summary>A set job's output folder as <c>vmtex convert-set</c> writes it (names and report as in T11-13a/T11-14).</summary>
    internal static string SetFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var name in new[] { "skin_face_D_000001", "skin_face_N_000002", "skin_torso_D_000003", "skin_limbs_D_000004", "skin_review_000005",
                     "skin_FACE_MU1_face_D_000006", "skin_FACE_MU1_face_detail_000007", "skin_FACE_MU1_face_detail_review_000008",
                     "skin_LIPS_Red_face_D_000009", "skin_EYES_Blue_eyes_D_00000a", "skin_EYES_Blue_eyes_review_00000b", "skin_set_review_00000c" })
            File.WriteAllBytes(Path.Combine(folder, name + ".png"), Png());
        File.WriteAllText(Path.Combine(folder, "skin_set_00000d.txt"), """
            vmtex convert (set job): route v4 (Victoria 4), 2048 px, 5 file(s), 3 output set(s), name skin
            every file, its class (and how it was found) and its result:
              1. V4_Face.jpg
                 class:  diffuse:face (name (face))
                 result: converted: skin, tiles face (diffuse)
              2. FACE_MU1.jpg
                 class:  makeup:face (name (mu))
                 result: converted: skin_FACE_MU1, tiles face (diffuse); make-up detail map
              3. LIPS_Red.jpg
                 class:  lips:face (name (lips))
                 result: converted: skin_LIPS_Red, tiles face (diffuse)
              4. EYES_Blue.jpg
                 class:  eyes (name (eyes))
                 result: converted: skin_EYES_Blue, the eye map
              5. TEETH.jpg
                 class:  skip (name (TEETH))
                 result: skipped: name (TEETH)
            4 of 5 file(s) converted; each output set's own report has its coverage.
            """);
        File.WriteAllText(Path.Combine(folder, "job_00000e.json"), """{ "type": "convert", "inputs": [], "output": ".", "parameters": { "route": "v4", "classes": ",,,," } }""");
        return folder;
    }

    [Fact]
    public void A_set_job_folder_arrives_as_one_set_and_a_merge_folder_as_a_merged_face_detail()
    {
        string? pick = null;
        var fixture = Fixture(pickFolder: _ => pick);
        var tray = fixture.Studio.SkinBuilder;
        fixture.Studio.SelectedPage = tray;
        Assert.True(tray.AddFolderCommand.CanExecute(null));

        pick = SetFolder(fixture.Combine("vmtex", "set"));
        tray.AddFolderCommand.Execute(null);
        var set = Assert.Single(tray.Groups);
        Assert.True(set.IsSet);
        Assert.Equal("Set job · skin", set.Header);
        Assert.Equal(pick, set.Folder);
        Assert.Equal(["Face D", "Face N", "Torso D", "Limbs D", "Makeup face", "Makeup detail", "Lip map (face)", "Eye"], set.Items.Select(i => i.KindLabel));
        Assert.Contains("as one set", tray.Notice);

        // Merge layers (T11-16) has no tab: its folder holds the merged map and its record.
        var merge = Directory.CreateDirectory(fixture.Combine("vmtex", "merge")).FullName;
        File.WriteAllBytes(Path.Combine(merge, "lips_and_mu_face_detail_0000f1.png"), Png());
        File.WriteAllBytes(Path.Combine(merge, "lips_and_mu_merge_review_0000f2.png"), Png());
        File.WriteAllText(Path.Combine(merge, "lips_and_mu_merge_0000f3.json"), """{ "schemaVersion": 1, "kind": "faceDetail", "tile": "face", "output": "lips_and_mu_face_detail_0000f1.png" }""");
        File.WriteAllText(Path.Combine(merge, "job_0000f4.json"), """{ "type": "merge-layers", "inputs": ["a.png", "b.png"], "parameters": { "name": "lips_and_mu" } }""");
        pick = merge;
        tray.AddFolderCommand.Execute(null);
        Assert.Equal(2, tray.Groups.Count);
        var merged = tray.Groups[0]; // newest first
        Assert.Equal("Merge layers · lips_and_mu", merged.Header);
        Assert.Equal("Face detail, merged", Assert.Single(merged.Items).KindLabel);

        // A folder with no maps says so and adds nothing.
        pick = Directory.CreateDirectory(fixture.Combine("vmtex", "nothing")).FullName;
        tray.AddFolderCommand.Execute(null);
        Assert.Equal(2, tray.Groups.Count);
        Assert.True(tray.NoticeIsWarning);
        Assert.StartsWith("No maps found", tray.Notice);
    }

    [Fact]
    public async Task The_tray_survives_a_restart_with_kinds_changed_and_maps_removed()
    {
        var fixture = Fixture(new JobRegistry().Register(new FakeMaps("convert", "V4 Skin_face_D", "V4 Skin_torso_D", "V4 Skin_limbs_D")));
        var view = TextureStudioJobTests.Arrange(fixture, "convert", "v4");
        await view.RunAsync().WaitAsync(Limit);
        view.SendToSkinBuilderCommand.Execute(null);
        fixture.Studio.SkinBuilder.AddFolder(SetFolder(fixture.Combine("vmtex", "set")));
        var tray = fixture.Studio.SkinBuilder;
        var convert = tray.Groups[1];
        convert.Items[2].SelectedKind = SkinBuilderViewModel.KindChoices.Single(k => k.Id == "genitals-diffuse");
        convert.Items[0].RemoveCommand.Execute(null);
        Assert.True(File.Exists(fixture.Paths.SkinTrayFile));

        // A restart: a new studio over the same data folder.
        var again = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<System.Windows.Media.ImageSource?>(null), fixture.Paths, work: StudioWork.Inline);
        var restored = again.SkinBuilder;
        again.SelectedPage = restored;
        Assert.Equal(2, restored.Groups.Count);
        Assert.True(restored.Groups[0].IsSet);
        Assert.Equal(8, restored.Groups[0].Items.Count);
        var kept = restored.Groups[1];
        Assert.Equal(SkinTrayTools.Convert, kept.Model.Tool);
        Assert.Equal(["Torso D", "Genitals D"], kept.Items.Select(i => i.KindLabel));
        Assert.Equal(convert.Items.Skip(1).Select(i => i.Path), kept.Items.Select(i => i.Path));
        Assert.Null(restored.Notice);

        // Removing a group: the files stay where they are.
        var files = kept.Items.Select(i => i.Path).ToList();
        kept.RemoveCommand.Execute(null);
        Assert.Single(restored.Groups);
        Assert.All(files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public void A_missing_file_shows_as_missing_and_Remove_missing_takes_it_out()
    {
        var fixture = Fixture();
        var tray = fixture.Studio.SkinBuilder;
        var folder = SetFolder(fixture.Combine("vmtex", "set"));
        tray.AddFolder(folder);
        var group = tray.Groups[0];
        Assert.All(group.Items, i => Assert.False(i.IsMissing));
        Assert.NotNull(group.Items[0].Thumbnail); // inline work: decoded at once
        Assert.False(tray.RemoveMissingCommand.CanExecute(null));

        var gone = group.Items[1].Path;
        File.Delete(gone);
        fixture.Studio.SelectedPage = tray; // showing the tab looks at the files again
        Assert.True(group.Items[1].IsMissing);
        Assert.Null(group.Items[1].Thumbnail);
        Assert.Equal("8 maps from 1 send, 1 missing", tray.SummaryText);
        Assert.Contains("(1 missing)", group.DetailText);

        // A restart with the file still gone: listed, missing, no crash.
        var again = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<System.Windows.Media.ImageSource?>(null), fixture.Paths, work: StudioWork.Inline);
        again.SelectedPage = again.SkinBuilder;
        Assert.True(again.SkinBuilder.Groups[0].Items.Single(i => i.Path == gone).IsMissing);

        Assert.True(tray.RemoveMissingCommand.CanExecute(null));
        tray.RemoveMissingCommand.Execute(null);
        Assert.Equal(7, tray.Groups[0].Items.Count);
        Assert.DoesNotContain(tray.Groups[0].Items, i => i.Path == gone);
        Assert.Equal("Removed 1 missing map from the tray.", tray.Notice);
    }

    [Fact]
    public void A_corrupt_tray_file_falls_back_to_its_bak_or_starts_empty_and_says_so()
    {
        var fixture = Fixture();
        var tray = fixture.Studio.SkinBuilder;
        tray.AddFolder(SetFolder(fixture.Combine("vmtex", "set")));
        var other = Directory.CreateDirectory(fixture.Combine("vmtex", "one")).FullName;
        File.WriteAllBytes(Path.Combine(other, "x_face_D_000001.png"), Png());
        tray.AddFolder(other);
        var path = fixture.Paths.SkinTrayFile;

        File.WriteAllText(path, "{ not json");
        var fromBak = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<System.Windows.Media.ImageSource?>(null), fixture.Paths, work: StudioWork.Inline);
        fromBak.SelectedPage = fromBak.SkinBuilder;
        Assert.Single(fromBak.SkinBuilder.Groups); // the .bak: before the last send
        Assert.True(fromBak.SkinBuilder.NoticeIsWarning);
        Assert.Contains("previous copy was used", fromBak.SkinBuilder.Notice);
        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, fromBak.SkinBuilder.Store.LoadResult!.Status);

        File.WriteAllText(path, "[");
        File.WriteAllText(path + DataFile.BackupSuffix, "]");
        var empty = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<System.Windows.Media.ImageSource?>(null), fixture.Paths, work: StudioWork.Inline);
        empty.SelectedPage = empty.SkinBuilder;
        Assert.False(empty.SkinBuilder.HasGroups);
        Assert.Contains("starts empty", empty.SkinBuilder.Notice);
        // It still works: a send saves a new tray.
        empty.SkinBuilder.AddFolder(other);
        Assert.Single(empty.SkinBuilder.Groups);
    }

    [Fact]
    public void The_Skin_Builder_is_a_tab_of_its_own_with_its_guide_and_no_look_pickers()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        Assert.Equal(["Body swap", "Cleanup", "Brows", "Convert", "Skin Builder"],
            studio.Pages.Select(p => p is StudioTabViewModel t ? t.Title : ((SkinBuilderViewModel)p).Title));
        Assert.True(studio.ShowsPickers);

        studio.SelectedPage = studio.SkinBuilder;
        Assert.Same(studio.SkinBuilder, studio.SelectedPage);
        Assert.True(studio.IsSkinBuilderSelected);
        Assert.False(studio.ShowsPickers);
        Assert.False(studio.ShowsBodySet);
        Assert.Same(studio.SkinBuilder, studio.StudioDetail.Tab);
        Assert.Equal("Skin Builder", studio.StudioDetail.Guide.Title);
        Assert.Equal("The tray is empty.", studio.SkinBuilder.SummaryText);

        // Back to the tab that was on screen; and straight to another.
        studio.SelectedPage = studio.BodySwap;
        Assert.False(studio.IsSkinBuilderSelected);
        Assert.Same(studio.BodySwap, studio.SelectedPage);
        Assert.True(studio.ShowsBodySet);
        studio.SelectedPage = studio.SkinBuilder;
        studio.SelectedTab = studio.Cleanup;
        Assert.Same(studio.Cleanup, studio.SelectedPage);
        Assert.False(studio.IsSkinBuilderSelected);
        Assert.Same(studio.Cleanup, studio.StudioDetail.Tab);
    }
}
