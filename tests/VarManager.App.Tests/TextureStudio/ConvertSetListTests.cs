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
        Assert.Contains(files, f => f!.StartsWith("skin_face_D_", StringComparison.Ordinal));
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
}
