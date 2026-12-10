using System.Text;
using VarManager.App.Sections;
using VarManager.Core.Builder;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>D17-4: the Package Builder's Build button, its confirmation, the last build, changed files and the cleanup card.</summary>
public sealed class PackageBuilderBuildTests : IDisposable
{
    private const string Scene = "Saves/scene/Alice/Beach.json";
    private const string Thumb = "Saves/scene/Alice/Beach.jpg";
    private const string Skin = "Custom/Atom/Person/Textures/Alice/faceD.png";

    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _addon;
    private readonly string _archive;
    private readonly PendingQueue _queue;
    private readonly PackageBuildService _service;
    private readonly List<PackageProject> _saved = [];

    public PackageBuilderBuildTests()
    {
        _vam = _temp.Combine("VaM");
        _addon = Path.Combine(_vam, "AddonPackages");
        _archive = _temp.Combine("Archive");
        var data = _temp.Combine("Data");
        foreach (var folder in new[] { _vam, _addon, _archive, data })
            Directory.CreateDirectory(folder);
        var vam = new NoVam();
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), vam, new NoRecycleBin()), new ActionLog(data));
        _queue = new PendingQueue(data, fileOps, vam, () => new QueueLocations(_addon, _archive, null));
        _service = new PackageBuildService(data, _queue, () => new BuildLocations(_addon, _archive));
        Write(Scene, "{ \r\n   \"faceDiffuseUrl\" : \"" + Skin + "\"\r\n}");
        Write(Thumb, "jpg");
        Write(Skin, "png");
    }

    public void Dispose() => _temp.Dispose();

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_vam, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private static PackageProject Project() =>
        new() { Id = "p1", Creator = "Alice", PackageName = "Beach", Folders = ["Saves/scene/Alice"], Files = [Skin] };

    private PackageProjectEditorViewModel Editor(PackageProject project, bool withBuilder = true, string? vamRoot = "") =>
        new(project, vamRoot == "" ? _vam : vamRoot, p => { _saved.Add(p); return true; },
            catalogue: () => BuildCatalogue.Empty, builds: withBuilder ? _service : null, records: () => []);

    private static async Task<PackageProjectEditorViewModel> Ready(PackageProjectEditorViewModel editor)
    {
        await editor.LastWork;
        return editor;
    }

    private static async Task Build(PackageProjectEditorViewModel editor)
    {
        editor.BuildCommand.Execute(null);
        await editor.LastWork;
    }

    [Fact]
    public async Task Build_is_on_only_with_a_builder_a_VaM_folder_valid_names_files_and_a_licence_it_can_write()
    {
        var editor = await Ready(Editor(Project()));
        Assert.True(editor.CanBuild);
        Assert.True(editor.BuildCommand.CanExecute(null));
        Assert.Null(editor.BuildHint);
        Assert.Equal("Builds as Alice.Beach.1.var", editor.FullNameText);

        Assert.False((await Ready(Editor(Project(), withBuilder: false))).CanBuild);
        Assert.False((await Ready(Editor(Project(), withBuilder: false))).HasBuilder);
        var noVam = await Ready(Editor(Project(), vamRoot: null));
        Assert.False(noVam.CanBuild);
        Assert.Contains("VaM folder", noVam.BuildHint);

        editor.PackageName = "Be.ach";
        Assert.False(editor.CanBuild);
        Assert.False(editor.BuildCommand.CanExecute(null));
        Assert.Contains("creator and package name", editor.BuildHint);
        editor.PackageName = "Beach";
        Assert.True(editor.CanBuild);

        editor.License = "PC EA";
        Assert.False(editor.CanBuild);
        Assert.Contains("PC EA", editor.BuildHint);
        editor.License = "PC";
        Assert.True(editor.CanBuild);

        var empty = await Ready(Editor(new PackageProject { Id = "p2", Creator = "Alice", PackageName = "Empty" }));
        Assert.False(empty.CanBuild);
        Assert.Contains("Tick the files", empty.BuildHint);
    }

    [Fact]
    public async Task Build_is_off_while_a_build_runs_and_then_stages_the_package_in_Pending()
    {
        var project = Project();
        var editor = await Ready(Editor(project));

        editor.BuildCommand.Execute(null);
        Assert.True(editor.IsBuilding);
        Assert.False(editor.CanBuild);
        Assert.False(editor.BuildCommand.CanExecute(null));
        Assert.Equal(PackageProjectEditorViewModel.BuildTab, editor.SelectedTab);
        await editor.LastWork;

        Assert.False(editor.IsBuilding);
        Assert.True(editor.CanBuild);
        Assert.False(editor.BuildMessageIsError, editor.BuildMessage);
        Assert.StartsWith("Built and checked Alice.Beach.1.var. It waits in Pending", editor.BuildMessage);
        var entry = Assert.Single(_queue.Entries);
        Assert.Equal("Build Alice.Beach.1", entry.Title);
        Assert.Equal(1, project.LastBuildVersion);
        Assert.Contains(project, _saved);
        Assert.True(editor.HasLastBuild);
        Assert.Equal("Last built as version 1", editor.LastBuildText);
        Assert.StartsWith("Waiting in Pending", editor.LastBuildState);
        Assert.Equal("Builds as Alice.Beach.2.var", editor.FullNameText);
        Assert.False(editor.CanCleanUp); // not in AddonPackages yet
        Assert.Empty(editor.Changes);
        Assert.StartsWith("No changes since version 1", editor.ChangesSummary);
    }

    [Fact]
    public async Task Problems_ask_first_and_Build_anyway_builds()
    {
        Write(Scene, "{ \r\n   \"faceDiffuseUrl\" : \"Custom/Atom/Person/Textures/Alice/gone.png\"\r\n}");
        var editor = await Ready(Editor(Project()));

        await Build(editor);

        Assert.True(editor.ConfirmingBuild);
        Assert.Empty(_queue.Entries);
        var problem = Assert.Single(editor.BuildProblems);
        Assert.Contains("gone.png", problem);
        Assert.StartsWith("The check found 1 problem.", editor.ConfirmBuildText);
        Assert.True(editor.BuildAnywayCommand.CanExecute(null));

        editor.CancelBuildCommand.Execute(null);
        Assert.False(editor.ConfirmingBuild);
        Assert.Empty(_queue.Entries);

        await Build(editor);
        editor.BuildAnywayCommand.Execute(null);
        await editor.LastWork;

        Assert.False(editor.ConfirmingBuild);
        var entry = Assert.Single(_queue.Entries);
        Assert.Contains(entry.Warnings, w => w.Contains("1 reference problem"));
    }

    [Fact]
    public async Task After_Apply_the_cleanup_card_offers_the_loose_originals_and_stages_them()
    {
        var project = Project();
        var editor = await Ready(Editor(project));
        await Build(editor);
        _queue.Apply(allowWhileVamRunning: false);
        editor.LibraryChanged();
        await editor.LastWork;

        Assert.True(editor.IsInstalled);
        Assert.Equal("In AddonPackages.", editor.LastBuildState);
        Assert.True(editor.CanCleanUp);
        editor.CleanUpCommand.Execute(null);
        await editor.LastWork;

        var cleanup = editor.Cleanup!;
        Assert.NotNull(cleanup);
        Assert.False(editor.CanCleanUp);
        // The skin is identical; the scene is rewritten (SELF:/), so it and its thumbnail stay unless ticked.
        Assert.Equal(1, cleanup.SelectedCount);
        Assert.Equal("Archive 1 file", cleanup.StageText);
        Assert.True(cleanup.HasRewritten);
        Assert.Equal("Kept: rewritten in the package", cleanup.Items.Single(i => i.Path == Scene).Action);
        Assert.Equal("Kept: goes with a file that stays", cleanup.Items.Single(i => i.Path == Thumb).Action);
        cleanup.IncludeRewritten = true;
        Assert.Equal(3, cleanup.SelectedCount);

        cleanup.StageCommand.Execute(null);

        Assert.Null(editor.Cleanup);
        Assert.Equal(3, _queue.Entries.Count(e => e.Action == LooseCleanup.Action));
        Assert.StartsWith("3 files put in Pending", editor.BuildMessage);
    }

    [Fact]
    public async Task Reopening_a_project_shows_the_files_changed_since_its_last_build()
    {
        var project = Project();
        var editor = await Ready(Editor(project));
        await Build(editor);

        Write(Skin, "a new skin");
        Write("Saves/scene/Alice/Second.json", "{}");
        var reopened = await Ready(Editor(project));

        Assert.Equal([("faceD.png", "Changed"), ("Second.json", "Added")], reopened.Changes.Select(c => (c.Name, c.KindText)));
        Assert.StartsWith("Since version 1: 1 changed, 1 added.", reopened.ChangesSummary);
        Assert.Equal("Builds as Alice.Beach.2.var", reopened.FullNameText);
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
