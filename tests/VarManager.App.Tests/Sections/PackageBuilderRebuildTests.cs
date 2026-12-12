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
    private readonly string _data;
    private Action<string>? _hashing;

    public PackageBuilderRebuildTests()
    {
        _vam = _temp.Combine("VaM");
        _addon = Path.Combine(_vam, "AddonPackages");
        _archive = _temp.Combine("Archive");
        var data = _data = _temp.Combine("Data");
        foreach (var folder in new[] { _vam, _addon, _archive, data })
            Directory.CreateDirectory(folder);
        var vam = new NoVam();
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive, _vam), vam, new NoRecycleBin()), new ActionLog(data));
        _queue = new PendingQueue(data, fileOps, vam, () => new QueueLocations(_addon, _archive, null, VamRoot: _vam));
        _service = new PackageBuildService(data, _queue, () => new BuildLocations(_addon, _archive), hash: path =>
        {
            _hashing?.Invoke(path);
            return FileHash.Sha256(path);
        });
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
        var report = _queue.Apply(allowWhileVamRunning: false);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        _service.Applied([editor.Project], report, _vam);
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

    private void AssertNotHeld()
    {
        using var hold = _queue.TryHold();
        Assert.NotNull(hold);
    }

    [Fact]
    public async Task An_Apply_is_kept_waiting_until_the_build_is_staged_and_never_longer()
    {
        var project = Project();
        var editor = await Open(project);
        var heldWhileStaging = new List<bool>();
        void Staged(object? sender, EventArgs e)
        {
            using var hold = _queue.TryHold();
            heldWhileStaging.Add(hold is null);
        }
        _queue.Changed += Staged;
        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        _queue.Changed -= Staged;
        Assert.Equal([true], heldWhileStaging);
        AssertNotHeld();

        // Asking about a missing file.
        project.Files.Add("Custom/gone.png");
        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        Assert.True(editor.ConfirmingMissing);
        AssertNotHeld();
        project.Files.Remove("Custom/gone.png");

        // The queue can't be saved: nothing is staged, and it says so.
        using (new FileStream(Path.Combine(_data, PendingQueue.FileName + ".tmp"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            editor.BuildCommand.Execute(null);
            await editor.LastWork;
        }
        Assert.True(editor.BuildMessageIsError);
        Assert.Contains("it isn't in Pending", editor.BuildMessage);
        Assert.Equal(1, _queue.Count);
        Assert.Single(project.Builds);
        AssertNotHeld();

        // The build fails: a file is in use.
        using (new FileStream(Full(Skin), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            editor.BuildCommand.Execute(null);
            await editor.LastWork;
        }
        Assert.True(editor.BuildMessageIsError);
        AssertNotHeld();

        // Cancelled.
        void Cancel(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(editor.WorkText) && editor.WorkText == "Building…")
                editor.CancelWorkCommand.Execute(null);
        }
        editor.PropertyChanged += Cancel;
        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        editor.PropertyChanged -= Cancel;
        Assert.Equal("Stopped. Nothing was built.", editor.BuildMessage);
        AssertNotHeld();

        // Refused while Pending applies.
        using (_queue.TryHold())
        {
            editor.BuildCommand.Execute(null);
            await editor.LastWork;
            Assert.Equal(PackageBuildService.Busy, editor.BuildMessage);
        }
        AssertNotHeld();
    }

    [Fact]
    public async Task Many_builds_with_an_Apply_pressed_meanwhile_leave_memory_and_file_the_same()
    {
        var editor = await Open(Project());
        for (var round = 1; round <= 15; round++)
        {
            _queue.Stage("Test", "Copy", [PendingStep.Copy(Full(Skin), Full($"Custom/copy{round}.png"))]);
            using var building = new ManualResetEventSlim();
            void Started(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(editor.IsBuilding))
                    building.Set();
            }
            editor.PropertyChanged += Started;
            var apply = Task.Run(() =>
            {
                building.Wait();
                return _queue.Apply(allowWhileVamRunning: false);
            });
            editor.BuildCommand.Execute(null);
            await editor.LastWork;
            editor.PropertyChanged -= Started;
            Assert.False(editor.BuildMessageIsError, editor.BuildMessage);
            var report = await apply;

            Assert.Null(report.SaveError);
            Assert.Equal(2, report.Entries.Count(e => e.Status == EntryRunStatus.Done)); // the copy and the build
            Assert.Equal(0, _queue.Count);
            Assert.DoesNotContain("\"steps\"", File.ReadAllText(Path.Combine(_data, PendingQueue.FileName)));
            Assert.True(File.Exists(Path.Combine(_addon, $"Alice.Beach.{round}.var")));
            _service.Applied([editor.Project], report, _vam);
            editor.LibraryChanged();
            await editor.LastWork;
        }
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

    [Fact]
    public async Task A_file_deleted_after_it_was_put_back_is_shown_and_the_build_offers_its_archived_copy()
    {
        var editor = await BuiltAndCleanedUp(Project());
        editor.PutBackCommand.Execute(null);
        await editor.LastWork;
        await Apply(editor);
        File.Delete(Full(Thumb));
        editor.LibraryChanged();
        await editor.LastWork;

        Assert.Contains("1 removed after being put back", editor.IncludedSummary);
        Assert.DoesNotContain("missing", editor.IncludedSummary);
        var item = editor.Included.Single(i => i.Path == Thumb);
        Assert.Equal((IncludedItemViewModel.Removed, true), (item.State, item.IsMissing));
        Assert.StartsWith("Put back, then removed", item.Detail);
        var change = Assert.Single(editor.Changes);
        Assert.Equal((Thumb, "Removed"), (change.Path, change.KindText));
        Assert.StartsWith("After it was put back", change.Detail);

        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        Assert.True(editor.ConfirmingMissing);
        Assert.Equal("1 file was put back from the archive and is gone again. Build version 2 with the archived copy, or without it?", editor.ConfirmMissingText);
        Assert.Equal((true, "Use the archived copy", "Build without it"), (editor.CanUseArchived, editor.UseArchivedText, editor.BuildWithoutText));

        editor.UseArchivedCommand.Execute(null);
        await editor.LastWork;
        Assert.False(editor.ConfirmingMissing);
        await Apply(editor);
        Assert.Equal("jpg", Package(2)[Thumb]);
        Assert.Equal(IncludedItemViewModel.Archived, editor.Included.Single(i => i.Path == Thumb).State); // the answer is remembered
    }

    [Fact]
    public async Task The_build_message_names_a_link_to_an_archived_file_taken_out()
    {
        var editor = await BuiltAndCleanedUp(Project());
        editor.RemoveIncludedCommand.Execute(editor.Included.Single(i => i.Path == Skin));
        await editor.LastWork;
        editor.BuildCommand.Execute(null);
        await editor.LastWork;

        Assert.Contains($"\nIt links to {Skin}, which is kept in the archive but isn't in this project.", editor.BuildMessage);
        Assert.False(editor.BuildMessageIsError);
    }

    [Fact]
    public async Task Checking_archived_files_shows_how_far_it_is_and_can_be_cancelled()
    {
        var editor = await BuiltAndCleanedUp(Project());
        var saves = editor.Roots.Single(r => r.Name == "Saves");
        var runs = new (Action Start, Func<string> Says)[]
        {
            (() => editor.CheckCommand.Execute(null), () => editor.CheckSummary),
            (() => editor.BuildCommand.Execute(null), () => editor.BuildMessage),
            (() => editor.LookForChangesCommand.Execute(null), () => editor.ChangesSummary),
            (() => saves.IsExpanded = true, () => saves.IsExpanded ? "" : "Stopped"),
        };
        var day = 0;
        foreach (var (start, says) in runs)
        {
            foreach (var copy in Directory.EnumerateFiles(_archive, "*", SearchOption.AllDirectories)) // another date: hashed again
                File.SetLastWriteTimeUtc(copy, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(++day));
            using var reached = new ManualResetEventSlim();
            using var go = new ManualResetEventSlim();
            _hashing = _ =>
            {
                reached.Set();
                go.Wait();
            };
            start();
            await Task.Run(reached.Wait);
            await Task.Run(() => SpinWait.SpinUntil(() => editor.WorkText.StartsWith("Checking the files kept in the archive: 1 of 3", StringComparison.Ordinal)));
            Assert.True(editor.IsWorking);

            editor.CancelWorkCommand.Execute(null);
            go.Set();
            await editor.LastWork;

            Assert.Contains("topped", says());
            Assert.Empty(_queue.Entries);
            _hashing = null;
        }
        Assert.False(editor.IsChecking);
        Assert.False(editor.IsBuilding);
        saves.IsExpanded = true; // opening it again reads it
        await editor.LastWork;
        Assert.Equal("scene", Assert.Single(saves.Children).Name);
        editor.CheckCommand.Execute(null);
        await editor.LastWork;
        Assert.Empty(editor.CheckIssues);
    }

    [Fact]
    public async Task An_Apply_is_noted_with_its_project_also_before_the_screen_was_opened()
    {
        var project = Project();
        var editor = await BuiltAndCleanedUp(project);
        var store = new PackageProjectStore(_data);
        store.Save(project, DateTimeOffset.Now);
        editor.PutBackCommand.Execute(null);
        var section = new PackageBuilderSectionViewModel(store, () => _vam, builds: _service, records: () => []);

        section.Applied(_queue.Apply(allowWhileVamRunning: false));

        Assert.Empty(section.Projects);
        Assert.Equal(new[] { Scene, Thumb, Skin }.Order(), Assert.Single(store.LoadAll().Projects).PutBack!.Order());
    }

    [Fact]
    public async Task A_build_found_in_AddonPackages_counts_as_applied_when_the_Apply_was_not_noted()
    {
        var saves = 0;
        var project = Project();
        var editor = new PackageProjectEditorViewModel(project, _vam, _ => { saves++; return true; }, catalogue: () => BuildCatalogue.Empty, builds: _service, records: () => []);
        await editor.LastWork;
        editor.BuildCommand.Execute(null);
        await editor.LastWork;
        Assert.False(project.LastBuild!.Applied);
        _queue.Apply(allowWhileVamRunning: false);
        saves = 0;

        editor.RefreshBuildStatus();
        await editor.LastWork;

        Assert.True(project.LastBuild!.Applied);
        Assert.Equal(1, saves);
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
