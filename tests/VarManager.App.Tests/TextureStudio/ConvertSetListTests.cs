using System.Windows.Media;
using VarManager.App.TextureStudio;
using VarManager.Fixtures;
using VarManager.Textures.Converter;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T11-13b: Convert's whole-set mode. A folder or a package becomes a review list, one row per image with a
/// thumbnail and a class picker preselected with the classifier's class and reason; a class changed in the
/// list ends up in the set job's <c>classes</c>, and Run converts the set. Synthetic DAZ library and
/// procedural skins only.
/// </summary>
public class ConvertSetListTests : IDisposable
{
    private readonly StudioFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    /// <summary>The synthetic V4 skin plus a make-up face and a teeth map.</summary>
    private string SetFolder(string name = "Set Skin")
    {
        var folder = SyntheticDaz.WriteSkin(_fixture.Combine("skins", name));
        File.WriteAllBytes(Path.Combine(folder, "skin_FACE_MU.png"), StudioFixture.Skin(64, 0.7f, 0.45f, 0.45f, 11));
        File.WriteAllBytes(Path.Combine(folder, "skin_Teeth.png"), StudioFixture.Skin(64, 0.9f, 0.9f, 0.85f, 12));
        return folder;
    }

    private ConvertTabViewModel WholeSet(string source)
    {
        var studio = _fixture.Studio;
        studio.SelectedTab = studio.Convert;
        var view = studio.Convert;
        view.SelectRoute("v4");
        view.Resolution = 2048;
        view.SelectMode(ConvertTabViewModel.WholeSetMode);
        view.SourceFolder = source;
        return view;
    }

    private static ConvertSetRow Row(ConvertTabViewModel view, string file) => Assert.Single(view.SetList.Rows, r => r.FileName == file);

    [Fact]
    public void Every_image_gets_a_row_with_a_thumbnail_and_the_classifiers_class_and_reason()
    {
        var view = WholeSet(SetFolder());

        Assert.True(view.IsWholeSet);
        Assert.Equal("Folder or package", view.SourceLabel);
        Assert.Equal(["skin_FACE.png", "skin_FACE_MU.png", "skin_LIMBS.png", "skin_Teeth.png", "skin_TORSO.png"],
            view.SetList.Rows.Select(r => r.FileName).Order(StringComparer.OrdinalIgnoreCase));
        foreach (var row in view.SetList.Rows)
        {
            var thumb = Assert.IsAssignableFrom<ImageSource>(row.Thumbnail);
            Assert.True(thumb.IsFrozen);
            Assert.True(thumb.Width <= ConvertSetListViewModel.ThumbnailSize && thumb.Height <= ConvertSetListViewModel.ThumbnailSize);
            Assert.False(row.IsChanged);
            Assert.NotEmpty(row.Reason);
            // The picker offers the route's classes.
            Assert.Equal(SetClass.All(RouteRegistry.TilesFor("v4")!), row.Classes);
        }
        Assert.Equal("diffuse:face", Row(view, "skin_FACE.png").Selected.ToString());
        Assert.Equal("makeup:face", Row(view, "skin_FACE_MU.png").Selected.ToString());
        Assert.Equal("skip", Row(view, "skin_Teeth.png").Selected.ToString());
        Assert.Contains("Teeth", Row(view, "skin_Teeth.png").Reason, StringComparison.Ordinal);

        Assert.True(view.CanBuild, view.ProblemsText);
        var job = JobFile.Parse(view.JobJson);
        Assert.Equal(ConvertJob.TypeName, job.Type);
        Assert.Equal(5, job.Inputs.Count);
        // Nothing changed: every class is left to the run, which classes them the same way.
        Assert.Equal(",,,,", job.Parameters["classes"]!.GetValue<string>());
        Assert.Equal("skin", job.Parameters["name"]!.GetValue<string>());
        Assert.Equal("skin", view.OutputName);
        Assert.Contains(view.Sources, s => s.Role == "Output set" && s.Value.StartsWith("skin_FACE_MU", StringComparison.Ordinal));
        Assert.Contains(view.Sources, s => s.Role == "Left out" && s.Value.StartsWith("skin_Teeth", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_characters_convert_with_a_head_each_and_the_list_says_which_head_is_used()
    {
        var folder = SyntheticDaz.WriteSkin(_fixture.Combine("skins", "Pair"));
        File.Move(Path.Combine(folder, "skin_FACE.png"), Path.Combine(folder, "AnnHeadA.png"));
        File.Move(Path.Combine(folder, "skin_TORSO.png"), Path.Combine(folder, "PairTorsoA.png"));
        File.Move(Path.Combine(folder, "skin_LIMBS.png"), Path.Combine(folder, "PairLimbsA.png"));
        File.WriteAllBytes(Path.Combine(folder, "BeaHeadA.png"), StudioFixture.Skin(64, 0.5f, 0.35f, 0.3f, 21));
        File.WriteAllBytes(Path.Combine(folder, "BeaMU01.png"), StudioFixture.Skin(64, 0.52f, 0.35f, 0.32f, 21));
        var view = WholeSet(folder);

        Assert.True(view.CanBuild, view.ProblemsText);
        Assert.Contains(view.Sources, s => s.Role == "Characters" && s.Value.StartsWith("Ann (AnnHeadA), Bea (BeaHeadA)", StringComparison.Ordinal));
        Assert.Contains(view.Sources, s => s.Role == "Note" && s.Value.StartsWith("If BeaHeadA is the same face with make-up, class it as make-up", StringComparison.Ordinal));
        Assert.Contains(view.Sources, s => s.Role == "Output set" && s.Value.Contains("on BeaHeadA", StringComparison.Ordinal));
        await view.RunAsync();

        Assert.False(view.RunFailed, view.RunStatus);
        var files = Directory.GetFiles(view.OutputFolder!, "*.png", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).ToList();
        foreach (var name in new[] { "AnnHeadA", "BeaHeadA", "BeaMU01", "PairTorsoA", "PairLimbsA" })
            Assert.Single(files, f => System.Text.RegularExpressions.Regex.IsMatch(f, $"^{name}_[0-9a-f]{{6}}\\.png$"));
        Assert.All(view.SetList.Rows, r => Assert.StartsWith("converted", r.Result, StringComparison.Ordinal));
    }

    [Fact]
    public void A_class_changed_in_the_list_ends_up_in_the_job()
    {
        var view = WholeSet(SetFolder());
        var makeup = Row(view, "skin_FACE_MU.png");

        makeup.Selected = SetClass.Skip;

        Assert.True(makeup.IsChanged);
        Assert.StartsWith("Changed by you. Found: makeup / variant (face)", makeup.Reason, StringComparison.Ordinal);
        Assert.Contains("1 class changed", view.SetList.Status, StringComparison.Ordinal);
        Assert.True(view.CanBuild, view.ProblemsText);
        var job = JobFile.Parse(view.JobJson);
        var classes = job.Parameters["classes"]!.GetValue<string>().Split(',');
        Assert.Equal(job.Inputs.Count, classes.Length);
        var index = job.Inputs.ToList().FindIndex(i => i.EndsWith("skin_FACE_MU.png", StringComparison.Ordinal));
        Assert.Equal("skip", classes[index]);
        Assert.All(classes.Where((_, i) => i != index), c => Assert.Equal("", c));
        Assert.DoesNotContain(view.Sources, s => s.Role == "Output set" && s.Value.StartsWith("skin_FACE_MU", StringComparison.Ordinal));

        // Another class with a map, then back: the job follows.
        makeup.Selected = new SetClass(SetKind.Lips, "face");
        Assert.Equal("lips:face", JobFile.Parse(view.JobJson).Parameters["classes"]!.GetValue<string>().Split(',')[index]);
        view.SetList.ResetCommand.Execute(null);
        Assert.False(makeup.IsChanged);
        Assert.Equal(",,,,", JobFile.Parse(view.JobJson).Parameters["classes"]!.GetValue<string>());
    }

    [Fact]
    public async Task Run_converts_the_set_with_the_changed_class()
    {
        var view = WholeSet(SetFolder());
        Row(view, "skin_FACE_MU.png").Selected = SetClass.Skip;
        Assert.True(view.CanBuild, view.ProblemsText);

        await view.RunAsync();

        Assert.False(view.RunFailed, view.RunStatus);
        var files = Directory.EnumerateFiles(view.OutputFolder!, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
        Assert.Contains(files, f => f!.StartsWith("skin_FACE_", StringComparison.Ordinal));
        Assert.Contains(files, f => f!.StartsWith("skin_set_", StringComparison.Ordinal));
        Assert.DoesNotContain(files, f => f!.StartsWith("skin_FACE_MU", StringComparison.Ordinal));
        var report = File.ReadAllText(Directory.EnumerateFiles(view.OutputFolder!, "skin_set_*.txt", SearchOption.AllDirectories).Single());
        Assert.Contains("skin_FACE_MU", report, StringComparison.Ordinal);
        Assert.NotEmpty(view.History);
    }

    [Fact]
    public void A_package_is_read_through_the_package_reader_and_never_changed()
    {
        var builder = new VarBuilder("Ash", "SkinSet", 1);
        foreach (var (name, seed) in new[] { ("FACE", 1), ("TORSO", 2), ("LIMBS", 3) })
            builder.AddFile($"Custom/Atom/Person/Textures/Ash/skin_{name}.png", StudioFixture.Skin(64, 0.8f, 0.6f, 0.5f, seed));
        var package = builder.Build(Directory.CreateDirectory(_fixture.Combine("packages")).FullName);
        var before = File.ReadAllBytes(package);
        var time = File.GetLastWriteTimeUtc(package);

        var view = WholeSet(package);

        Assert.Equal(3, view.SetList.Rows.Count);
        Assert.All(view.SetList.Rows, r => Assert.StartsWith(package + ":/Custom/", r.Source, StringComparison.Ordinal));
        Assert.True(view.CanBuild, view.ProblemsText);
        Assert.All(JobFile.Parse(view.JobJson).Inputs, i => Assert.StartsWith(package + ":/", i, StringComparison.Ordinal));
        Assert.Equal(before, File.ReadAllBytes(package));
        Assert.Equal(time, File.GetLastWriteTimeUtc(package));
    }

    [Fact]
    public void A_route_change_classes_the_list_again_and_map_by_map_is_unchanged()
    {
        var folder = SetFolder();
        var view = WholeSet(folder);
        Row(view, "skin_FACE_MU.png").Selected = SetClass.Skip;

        view.SelectRoute("g3");

        Assert.Equal(SetClass.All(RouteRegistry.TilesFor("g3")!), Row(view, "skin_FACE.png").Classes);
        Assert.Equal(SetClass.Skip, Row(view, "skin_FACE_MU.png").Selected); // the change the new route allows stays

        view.SelectRoute("v4");
        view.SelectMode(ConvertTabViewModel.MapByMapMode);
        Assert.False(view.IsWholeSet);
        Assert.Equal("Skin folder", view.SourceLabel);
        // Map by map: the convert job of before, no classes.
        if (view.CanBuild)
            Assert.False(JobFile.Parse(view.JobJson).Parameters.ContainsKey("classes"));
    }

    [Fact]
    public void No_source_or_no_images_is_a_problem_not_a_job()
    {
        var view = WholeSet("");
        Assert.False(view.CanBuild);
        Assert.Contains("Choose the folder or package", view.ProblemsText, StringComparison.Ordinal);

        var empty = Directory.CreateDirectory(_fixture.Combine("skins", "empty")).FullName;
        view.SourceFolder = empty;
        Assert.False(view.CanBuild);
        Assert.Contains("No images", view.ProblemsText, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreadable_image_is_listed_left_out_of_the_job_and_the_classes_stay_aligned()
    {
        var folder = SetFolder();
        // Sorts first, so every readable image's index in the job is one less than its row's.
        File.WriteAllBytes(Path.Combine(folder, "aaa_broken.png"), [1, 2, 3, 4]);
        var view = WholeSet(folder);

        Assert.Equal(6, view.SetList.Rows.Count);
        var broken = Row(view, "aaa_broken.png");
        Assert.False(broken.IsReadable);
        Assert.Null(broken.Thumbnail);
        Assert.StartsWith("Can't be read", broken.Reason, StringComparison.Ordinal);

        Row(view, "skin_FACE_MU.png").Selected = new SetClass(SetKind.Lips, "face");

        Assert.True(view.CanBuild, view.ProblemsText);
        var job = JobFile.Parse(view.JobJson);
        Assert.Equal(5, job.Inputs.Count);
        Assert.DoesNotContain(job.Inputs, i => i.EndsWith("aaa_broken.png", StringComparison.Ordinal));
        var classes = job.Parameters["classes"]!.GetValue<string>().Split(',');
        Assert.Equal(job.Inputs.Count, classes.Length);
        for (var i = 0; i < job.Inputs.Count; i++)
            Assert.Equal(job.Inputs[i].EndsWith("skin_FACE_MU.png", StringComparison.Ordinal) ? "lips:face" : "", classes[i]);
        Assert.Contains(view.Sources, s => s.Role == "Left out" && s.Value.StartsWith("aaa_broken.png: can't be read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task After_a_run_each_row_shows_its_files_result_until_a_class_changes()
    {
        var view = WholeSet(SetFolder());
        var makeup = Row(view, "skin_FACE_MU.png");
        makeup.Selected = SetClass.Skip;

        await view.RunAsync();

        Assert.False(view.RunFailed, view.RunStatus);
        Assert.All(view.SetList.Rows, r => Assert.True(r.HasResult, r.FileName));
        Assert.StartsWith("converted", Row(view, "skin_FACE.png").Result, StringComparison.Ordinal);
        Assert.StartsWith("skipped", makeup.Result, StringComparison.Ordinal);
        Assert.StartsWith("skipped", Row(view, "skin_Teeth.png").Result, StringComparison.Ordinal);
        // The tab shows the set's own review sheet (every file with its class and result).
        Assert.Contains("_set_review_", Path.GetFileName(view.ReviewSheetPath), StringComparison.Ordinal);

        makeup.Selected = new SetClass(SetKind.Makeup, "face");
        Assert.All(view.SetList.Rows, r => Assert.False(r.HasResult, r.FileName));
    }

    /// <summary>Holds each read until the test lets it run, so two sources can overlap.</summary>
    private sealed class HeldWork : StudioWork
    {
        public readonly List<Action> Held = [];

        public override Task<T> Run<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>();
            Held.Add(() =>
            {
                try
                {
                    done.SetResult(work());
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            });
            return done.Task;
        }
    }

    [Fact]
    public async Task A_source_chosen_while_another_is_read_stops_the_old_read()
    {
        var first = SetFolder("First");
        var second = SyntheticDaz.WriteSkin(_fixture.Combine("skins", "Second"));
        var work = new HeldWork();
        var list = new ConvertSetListViewModel(work, () => { });
        var route = RouteRegistry.TilesFor("v4");

        list.Load(first, route);
        var firstRead = list.Pending;
        list.Load(second, route);
        var secondRead = list.Pending;
        Assert.True(list.IsLoading);

        work.Held[1]();
        await secondRead;
        work.Held[0]();
        await firstRead;

        Assert.False(list.IsLoading);
        Assert.Equal(3, list.Rows.Count);
        Assert.All(list.Rows, r => Assert.StartsWith(second, r.Source, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_folder_with_far_more_images_than_a_set_is_a_problem_not_read()
    {
        var folder = Directory.CreateDirectory(_fixture.Combine("skins", "drive")).FullName;
        for (var i = 0; i <= ConvertSetListViewModel.MaxImages; i++)
            File.WriteAllBytes(Path.Combine(folder, $"img{i:D4}.png"), [0]);

        var view = WholeSet(folder);

        Assert.Empty(view.SetList.Rows);
        Assert.False(view.CanBuild);
        Assert.Contains("more than a skin's set", view.ProblemsText, StringComparison.Ordinal);
    }
}
