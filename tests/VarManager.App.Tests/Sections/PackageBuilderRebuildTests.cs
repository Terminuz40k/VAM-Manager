using System.IO.Compression;
using System.Text;
using VarManager.App.Sections;
using VarManager.Core.Builder;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>
/// D17-6: changing a project after it was built and its loose originals were cleaned up: the files kept in the
/// archive are still part of the project, for the list, the check, the suggestions, the changes and the next build.
/// </summary>
public sealed class PackageBuilderRebuildTests : IDisposable
{
    private const string Scene = "Saves/scene/Alice/Beach.json";
    private const string Thumb = "Saves/scene/Alice/Beach.jpg";
    private const string Skin = "Custom/Atom/Person/Textures/Alice/faceD.png";
    private const string Second = "Saves/scene/Alice/Second.json";

    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _addon;
    private readonly string _archive;
    private readonly PendingQueue _queue;
    private readonly PackageBuildService _service;

    public PackageBuilderRebuildTests()
    {
        _vam = _temp.Combine("VaM");
        _addon = Path.Combine(_vam, "AddonPackages");
        _archive = _temp.Combine("Archive");
        var data = _temp.Combine("Data");
        foreach (var folder in new[] { _vam, _addon, _archive, data })
            Directory.CreateDirectory(folder);
        var vam = new NoVam();
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive, _vam), vam, new NoRecycleBin()), new ActionLog(data));
        _queue = new PendingQueue(data, fileOps, vam, () => new QueueLocations(_addon, _archive, null, VamRoot: _vam));
        _service = new PackageBuildService(data, _queue, () => new BuildLocations(_addon, _archive));
        Write(Scene, "{ \r\n   \"faceDiffuseUrl\" : \"" + Skin + "\"\r\n}");
        Write(Thumb, "jpg");
        Write(Skin, "png");
    }

    public void Dispose() => _temp.Dispose();

    private string Full(string relative) => Path.Combine(_vam, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), text, new UTF8Encoding(false));
    }

    private static PackageProject Project() =>
        new() { Id = "p1", Creator = "Alice", PackageName = "Beach", Folders = ["Saves/scene/Alice"], Files = [Skin] };

    private async Task<PackageProjectEditorViewModel> Open(PackageProject project)
    {
        var editor = new PackageProjectEditorViewModel(project, _vam, _ => true, catalogue: () => BuildCatalogue.Empty, builds: _service, records: () => []);
        await editor.LastWork;
        return editor;
    }

    private async Task Apply(PackageProjectEditorViewModel editor)
    {
        Assert.All(_queue.Apply(allowWhileVamRunning: false).Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        editor.LibraryChanged();
        await editor.LastWork;
    }

    /// <summary>Version 1 built and applied, then every loose original cleaned up and applied.</summary>
    private async Task<PackageProjectEditorViewModel> BuiltAndCleanedUp(PackageProject project)
    {
        var editor = await Open(project);
        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        await Apply(editor);
        editor.CleanUpCommand.Execute(null);
        await editor.LastWork;
        editor.Cleanup!.IncludeRewritten = true;
        editor.Cleanup.StageCommand.Execute(null);
        await Apply(editor);
        foreach (var path in new[] { Scene, Thumb, Skin })
            Assert.False(File.Exists(Full(path)), path);
        return editor;
    }

    private Dictionary<string, string> Package(int version)
    {
        using var zip = ZipFile.OpenRead(Path.Combine(_addon, $"Alice.Beach.{version}.var"));
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }

    [Fact]
    public async Task After_a_cleanup_a_new_scene_that_names_a_version_1_file_has_no_broken_link_and_version_2_holds_both()
    {
        var editor = await BuiltAndCleanedUp(Project());
        Write(Second, "{ \r\n   \"faceDiffuseUrl\" : \"" + Skin + "\"\r\n}");

        editor.CheckCommand.Execute(null);
        await editor.LastWork;
        Assert.Empty(editor.CheckIssues.Select(i => i.Title));

        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        Assert.False(editor.ConfirmingBuild, string.Join("\n", editor.BuildProblems));
        Assert.False(editor.BuildMessageIsError, editor.BuildMessage);
        await Apply(editor);

        var package = Package(2);
        Assert.Equal(["meta.json", Second, Skin, Scene, Thumb], package.Keys.Order(StringComparer.Ordinal).OrderBy(k => k == "meta.json" ? 0 : k == Second ? 1 : k == Skin ? 2 : k == Scene ? 3 : 4));
        Assert.Contains($"\"SELF:/{Skin}\"", package[Second]);
        Assert.Contains($"\"SELF:/{Skin}\"", package[Scene]); // a version 1 file that names another one
        Assert.Equal("png", package[Skin]);
        Assert.Contains("\"hadReferenceIssues\" : \"false\"", package["meta.json"]);
    }

    [Fact]
    public async Task After_a_build_the_screen_says_how_to_change_the_project_and_which_version_comes_next()
    {
        var editor = await Open(Project());
        Assert.Equal("Build version 1", editor.BuildText);
        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        await Apply(editor);

        Assert.True(editor.HasLastBuild);
        Assert.Equal("Build version 2", editor.BuildText);
        Assert.Equal("To change it, add or remove files on the Files tab. Then press Build version 2.", editor.NextVersionText);
        editor.SelectedTab = PackageProjectEditorViewModel.BuildTab;
        editor.ChangeFilesCommand.Execute(null);
        Assert.Equal(PackageProjectEditorViewModel.FilesTab, editor.SelectedTab);
        Assert.False(editor.HasArchived);
    }

    [Fact]
    public async Task Cleaned_up_files_are_listed_in_the_project_and_can_be_taken_out()
    {
        var editor = await BuiltAndCleanedUp(Project());

        Assert.True(editor.HasArchived);
        Assert.True(editor.AllArchived);
        Assert.Contains("Version 2 still contains them", editor.ArchivedText);
        Assert.Contains("3 kept in the archive", editor.IncludedSummary);
        Assert.Equal("3", editor.FilesBadge);
        Assert.False(editor.HasChanges);
        Assert.Equal(IncludedItemViewModel.Archived, editor.Included.Single(i => i.Path == Skin).State);
        var thumb = editor.Included.Single(i => i.Path == Thumb);
        Assert.Equal((IncludedItemViewModel.Inside, IncludedItemViewModel.Archived), (thumb.Role, thumb.State));

        editor.RemoveIncludedCommand.Execute(thumb); // inside a ticked folder: it is left out
        await editor.LastWork;

        Assert.Equal([Thumb], editor.Project.Excluded);
        Assert.Equal("2", editor.FilesBadge);
        Assert.DoesNotContain(editor.Included, i => i.Path == Thumb && i.Role != IncludedItemViewModel.Excluded);
        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        await Apply(editor);
        Assert.Equal(new[] { "meta.json", Skin, Scene }.Order(StringComparer.Ordinal), Package(2).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_picker_and_its_search_show_files_kept_in_the_archive()
    {
        var editor = await BuiltAndCleanedUp(Project());

        var node = editor.Roots.Single(r => r.Name == "Saves");
        foreach (var name in new[] { "scene", "Alice" })
        {
            node.IsExpanded = true;
            await editor.LastWork;
            node = node.Children.Single(c => c.Name == name);
        }
        node.IsExpanded = true;
        await editor.LastWork;
        Assert.Equal(["Beach.jpg", "Beach.json"], node.Children.Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.All(node.Children, c => Assert.True(c is { IsArchived: true, IsChecked: true }));

        editor.SearchText = "faceD";
        await editor.LastWork;
        var found = Assert.Single(editor.SearchResults);
        Assert.Equal((Skin, true), (found.Path, found.IsArchived));
        Assert.Contains("kept in the archive", found.Note);
    }

    [Fact]
    public async Task A_version_1_file_taken_out_is_named_as_kept_in_the_archive_and_can_be_added_again()
    {
        var editor = await BuiltAndCleanedUp(Project());
        editor.RemoveIncludedCommand.Execute(editor.Included.Single(i => i.Path == Skin));
        Write(Second, "{ \r\n   \"faceDiffuseUrl\" : \"" + Skin + "\"\r\n}");
        editor.CheckCommand.Execute(null);
        await editor.LastWork;

        var issue = Assert.Single(editor.CheckIssues);
        Assert.Contains("is kept in the archive, not in this project", issue.Title);
        Assert.False(issue.IsBroken);
        Assert.True(issue.CanAdd);
        Assert.Equal("", editor.CheckBadge);

        issue.AddCommand.Execute(null);
        await editor.LastWork;
        editor.CheckCommand.Execute(null);
        await editor.LastWork;
        Assert.Empty(editor.CheckIssues);
        Assert.Contains(Skin, editor.Project.Files);
    }

    [Fact]
    public async Task A_file_found_nowhere_is_asked_about_before_the_build()
    {
        var editor = await BuiltAndCleanedUp(Project());
        File.WriteAllText(Path.Combine(_archive, "Alice", "_loose", "Alice.Beach.1", Skin.Replace('/', Path.DirectorySeparatorChar)), "another file");

        editor.BuildCommand.Execute(null);
        await editor.LastWork;

        Assert.True(editor.ConfirmingMissing);
        Assert.Equal([Skin], editor.MissingFiles.Select(m => m.Path));
        Assert.Equal("1 file of this project can't be found. Build version 2 without it?", editor.ConfirmMissingText);
        Assert.Equal("Build without it", editor.BuildWithoutText);
        Assert.Empty(_queue.Entries);

        editor.CancelBuildCommand.Execute(null);
        Assert.False(editor.ConfirmingMissing);
        Assert.Empty(_queue.Entries);

        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        editor.BuildWithoutMissingCommand.Execute(null);
        await editor.LastWork;
        Assert.False(editor.ConfirmingMissing);
        if (editor.ConfirmingBuild) // the scene's link to it is a real broken link now
        {
            Assert.Contains(editor.BuildProblems, p => p.Contains("faceD.png"));
            editor.BuildAnywayCommand.Execute(null);
            await editor.LastWork;
        }
        await Apply(editor);
        Assert.DoesNotContain(Skin, Package(2).Keys);
        Assert.Equal([Skin], editor.Project.LastBuild!.LeftOut);
    }

    [Fact]
    public async Task Putting_the_files_back_goes_through_Pending()
    {
        var editor = await BuiltAndCleanedUp(Project());

        editor.PutBackCommand.Execute(null);
        await editor.LastWork;

        Assert.Equal(3, _queue.Entries.Count);
        Assert.False(File.Exists(Full(Skin)));
        Assert.True(editor.HasBuildMessage);
        Assert.False(editor.BuildMessageIsError, editor.BuildMessage);
        await Apply(editor);

        Assert.Equal("png", File.ReadAllText(Full(Skin)));
        Assert.False(editor.HasArchived);
        Assert.False(editor.HasBuildMessage);
        Assert.Equal("3", editor.FilesBadge);
        Assert.False(editor.HasChanges);
    }

    private sealed class NoVam : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => File.Delete(path);
    }
}
