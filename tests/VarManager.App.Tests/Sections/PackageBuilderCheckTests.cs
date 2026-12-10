using VarManager.App.Sections;
using VarManager.Core.Builder;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>D17-3: the Package Builder's check list: dependencies, issues, "Add it" and "Fix".</summary>
public sealed class PackageBuilderCheckTests : IDisposable
{
    private const string Scene = "Saves/scene/Alice/Beach.json";
    private const string Morph = "Custom/Atom/Person/Morphs/female/Alice/Smile.vmi";
    private const string Skin = "Custom/Atom/Person/Textures/Alice/faceD.png";

    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly List<PackageProject> _saved = [];

    public PackageBuilderCheckTests()
    {
        _vam = _temp.Combine("VaM");
        Directory.CreateDirectory(_vam);
    }

    public void Dispose() => _temp.Dispose();

    private void Write(string relative, string text = "x")
    {
        var path = Path.Combine(_vam, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>A scene as VaM writes it: one pair per line.</summary>
    private void WriteScene(params (string Key, string Value)[] pairs) =>
        Write(Scene, "{ \r\n" + string.Join(", \r\n", pairs.Select(p => $"   \"{p.Key}\" : \"{p.Value}\"")) + "\r\n}");

    private PackageProjectEditorViewModel Editor(PackageProject project, BuildCatalogue? catalogue = null, string? vamRoot = "") =>
        new(project, vamRoot == "" ? _vam : vamRoot, p => { _saved.Add(p); return true; }, catalogue: () => catalogue ?? BuildCatalogue.Empty);

    private static PackageProject Project(params string[] files) =>
        new() { Id = "p1", Creator = "Alice", PackageName = "Sample", Files = [.. files] };

    private static async Task Check(PackageProjectEditorViewModel editor)
    {
        await editor.LastWork; // the first count
        editor.CheckCommand.Execute(null);
        await editor.LastWork;
    }

    [Fact]
    public async Task Each_dependency_shows_installed_or_missing_with_its_version_reference()
    {
        WriteScene(
            ("id", "Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam"),
            ("plugin#0", "Bob.Tools.13:/Custom/Scripts/Bob/Tool.cslist"),
            ("id", "Carol.Top.2:/Custom/Clothing/Female/Carol/Top/Top.vam"));
        var catalogue = new BuildCatalogue().Add("Bob.Hair", 4, license: "CC BY").Add("Bob.Tools", 13, hasScripts: true, license: "FC");
        var editor = Editor(Project(Scene), catalogue);

        await Check(editor);

        Assert.True(editor.HasCheck);
        Assert.False(editor.IsChecking);
        Assert.Equal(["Bob.Hair.latest", "Bob.Tools.13", "Carol.Top.latest"], editor.CheckDependencies.Select(d => d.Key));
        Assert.Equal(["Installed", "Installed", "Missing"], editor.CheckDependencies.Select(d => d.StatusText));
        Assert.Equal("Newest version · version 4 installed", editor.CheckDependencies[0].Detail);
        Assert.Equal("Exactly version 13 · version 13 installed", editor.CheckDependencies[1].Detail);
        Assert.Equal("Newest version · not installed", editor.CheckDependencies[2].Detail);
        Assert.True(editor.CheckDependencies[2].IsMissing);
        // A missing package shows in the dependencies, not again as an issue.
        Assert.False(editor.HasCheckIssues);
        Assert.Contains("3 dependencies, 1 missing", editor.CheckSummary);
    }

    [Fact]
    public async Task A_local_file_left_out_is_a_warning_naming_it_and_the_scene_and_Add_it_adds_it_with_its_companion()
    {
        WriteScene(("uid", Morph), ("faceDiffuseUrl", Skin));
        Write(Morph, "{}");
        Write(Morph[..^4] + ".vmb");
        Write(Skin);
        var project = Project(Scene, Skin);
        var editor = Editor(project);

        await Check(editor);

        var issue = Assert.Single(editor.CheckIssues);
        Assert.Equal($"{Morph} isn't in the package", issue.Title);
        Assert.Equal($"Used by {Scene}", issue.Detail);
        Assert.True(issue.CanAdd);
        Assert.False(issue.CanFix);
        Assert.False(issue.IsBroken);

        issue.AddCommand.Execute(null);
        await editor.LastWork;

        Assert.Contains(Morph, project.Files);
        Assert.Contains(Morph[..^4] + ".vmb", project.Files);
        Assert.Empty(editor.CheckIssues);
        Assert.False(editor.IsCheckStale);
        Assert.Same(project, _saved[^1]);
    }

    [Fact]
    public async Task A_missing_file_is_a_problem_without_a_fix()
    {
        WriteScene(("faceDiffuseUrl", Skin));
        var editor = Editor(Project(Scene));

        await Check(editor);

        var issue = Assert.Single(editor.CheckIssues);
        Assert.True(issue.IsBroken);
        Assert.False(issue.CanAdd);
        Assert.Equal($"{Skin} is missing", issue.Title);
        Assert.Contains("1 problem", editor.CheckSummary);
    }

    [Fact]
    public async Task Fix_writes_the_real_path_for_a_reference_whose_case_differs_and_leaves_the_scene_alone()
    {
        var written = Skin.ToLowerInvariant();
        WriteScene(("faceDiffuseUrl", written));
        Write(Skin);
        var before = File.ReadAllText(Path.Combine(_vam, Scene));
        var project = Project(Scene, Skin);
        var editor = Editor(project);

        await Check(editor);

        var issue = Assert.Single(editor.CheckIssues);
        Assert.True(issue.CanFix);
        Assert.False(issue.CanAdd);

        issue.FixCommand.Execute(null);
        await editor.LastWork;

        Assert.Equal(Skin, project.ReferenceFixes[written]);
        Assert.DoesNotContain(editor.CheckIssues, i => !i.IsFixed);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_vam, Scene)));

        // The stored fix shows as fixed, and Undo fix takes it out and brings the warning back.
        var shown = Assert.Single(editor.CheckIssues);
        Assert.True(shown.IsFixed);
        Assert.False(shown.CanFix);
        Assert.False(shown.CanAdd);
        Assert.Equal($"Fixed: {written} is built as {Skin}", shown.Title);
        Assert.Contains("1 fixed reference", editor.CheckSummary);
        Assert.Contains("no reference problems", editor.CheckSummary);

        shown.UndoFixCommand.Execute(null);
        await editor.LastWork;

        Assert.Empty(project.ReferenceFixes);
        Assert.Same(project, _saved[^1]);
        var again = Assert.Single(editor.CheckIssues);
        Assert.False(again.IsFixed);
        Assert.True(again.CanFix);
    }

    [Fact]
    public async Task A_check_that_fails_shows_an_error_notice_and_stops_checking()
    {
        WriteScene(("faceDiffuseUrl", Skin));
        var section = new PackageBuilderSectionViewModel(new PackageProjectStore(_temp.Combine("Data")), () => _vam,
            catalogue: () => throw new ArgumentException("the index is damaged"));
        section.OnActivated();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;

        await Check(editor);

        Assert.False(editor.IsChecking);
        Assert.False(editor.HasCheck);
        Assert.Equal("The check couldn't finish.", editor.CheckSummary);
        Assert.True(section.NoticeIsError);
        Assert.Contains("the index is damaged", section.Notice);
        Assert.True(editor.CheckCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_second_check_replaces_the_first_and_checking_ends_once()
    {
        WriteScene(("faceDiffuseUrl", Skin));
        var editor = Editor(Project(Scene));
        await editor.LastWork;

        editor.CheckCommand.Execute(null);
        var first = editor.LastWork;
        editor.CheckCommand.Execute(null); // CanExecute is false while checking; Execute still runs, as a re-check after Add it would
        await Task.WhenAll(first, editor.LastWork);

        Assert.False(editor.IsChecking);
        Assert.True(editor.HasCheck);
        Assert.Single(editor.CheckIssues);
    }

    [Fact]
    public async Task A_library_refresh_marks_a_shown_check_out_of_date()
    {
        WriteScene(("faceDiffuseUrl", Skin));
        var section = new PackageBuilderSectionViewModel(new PackageProjectStore(_temp.Combine("Data")), () => _vam);
        section.OnActivated();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;

        section.LibraryChanged();
        Assert.False(editor.IsCheckStale); // nothing shown yet

        await Check(editor);
        section.LibraryChanged();

        Assert.True(editor.IsCheckStale);
    }

    [Fact]
    public async Task The_reference_options_are_saved_and_a_change_after_a_check_marks_it_out_of_date()
    {
        WriteScene(("id", "Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam"));
        var project = Project(Scene);
        var editor = Editor(project, new BuildCatalogue().Add("Bob.Hair", 3));
        await Check(editor);
        Assert.Equal("Bob.Hair.latest", Assert.Single(editor.CheckDependencies).Key);

        editor.StandardReferenceOption = ReferenceOptions.Exact;

        Assert.Equal(ReferenceOptions.Exact, project.StandardReferenceOption);
        Assert.Same(project, _saved[^1]);
        Assert.True(editor.IsCheckStale);
        editor.CheckCommand.Execute(null);
        await editor.LastWork;
        Assert.Equal("Bob.Hair.3", Assert.Single(editor.CheckDependencies).Key);
        Assert.False(editor.IsCheckStale);

        editor.ScriptReferenceOption = "not an option";
        Assert.Equal(ReferenceOptions.Exact, project.ScriptReferenceOption);
    }

    [Fact]
    public void Without_a_VaM_folder_there_is_nothing_to_check()
    {
        var editor = Editor(Project(Scene), vamRoot: null);

        Assert.False(editor.CheckCommand.CanExecute(null));
        Assert.False(editor.HasCheck);
    }
}
