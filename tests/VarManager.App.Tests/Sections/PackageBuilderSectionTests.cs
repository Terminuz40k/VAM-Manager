using VarManager.App.Sections;
using VarManager.Core.Builder;
using VarManager.Core.Files;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>D17-2: the Package Builder screen: projects, the metadata form and the file picker.</summary>
public sealed class PackageBuilderSectionTests : IDisposable
{
    private static readonly DateTimeOffset When = new(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();
    private readonly string _data;
    private readonly string _vam;

    public PackageBuilderSectionTests()
    {
        _data = _temp.Combine("VarManagerData");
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

    private PackageBuilderSectionViewModel Section(IRecycleBin? bin = null) =>
        new(new PackageProjectStore(_data, bin), () => _vam, () => When);

    /// <summary>A loose scene that uses a morph and a texture, plus another file in Saves.</summary>
    private void Content()
    {
        Write("Saves/scene/Wren/Beach.json", """
            { "atoms": [ { "id": "Person", "type": "Person", "storables": [
              { "id": "geometry", "morphs": [ { "uid": "Custom/Atom/Person/Morphs/female/Wren/Smile.vmi", "value": "0.5" } ] },
              { "id": "textures", "faceDiffuseUrl": "Custom/Atom/Person/Textures/Wren/faceD.png" } ] } ] }
            """);
        Write("Saves/scene/Wren/Beach.jpg");
        Write("Saves/scene/Wren/Other.json", "{}");
        Write("Custom/Atom/Person/Morphs/female/Wren/Smile.vmi", "{}");
        Write("Custom/Atom/Person/Morphs/female/Wren/Smile.vmb");
        Write("Custom/Atom/Person/Textures/Wren/faceD.png");
    }

    private static async Task<PickerNodeViewModel> Open(PackageProjectEditorViewModel editor, PickerNodeViewModel node)
    {
        node.IsExpanded = true;
        await editor.LastWork;
        return node;
    }

    private static async Task<PickerNodeViewModel> Find(PackageProjectEditorViewModel editor, string path)
    {
        var parts = path.Split('/');
        var node = editor.Roots.Single(r => r.Name == parts[0]);
        foreach (var part in parts.Skip(1))
        {
            await Open(editor, node);
            node = node.Children.Single(c => c.Name == part);
        }
        return node;
    }

    [Fact]
    public async Task A_new_project_is_saved_and_survives_a_restart_with_its_form_and_last_build()
    {
        var section = Section();
        section.OnActivated();
        Assert.False(section.HasProjects);

        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.Creator = "Wren";
        editor.PackageName = "Beach";
        editor.License = "CC BY-NC";
        editor.Description = "A day at the beach.";
        editor.Credits = "Testers";
        editor.Instructions = "Load the scene.";
        editor.PromotionalLink = " https://example.invalid ";
        await editor.LastWork;
        // Typed fields are saved a moment after the last keystroke; closing the app saves what is waiting.
        section.Flush();

        Assert.Equal("Wren.Beach", section.SelectedProject!.Name);
        Assert.Equal("Not built yet", section.SelectedProject.LastBuildText);
        Assert.Equal("Builds as Wren.Beach.1.var", editor.FullNameText);

        // A restart: a new screen reads the saved files.
        var again = Section();
        again.OnActivated();
        var item = Assert.Single(again.Projects);
        Assert.Equal("Wren.Beach", item.Name);
        Assert.Equal("Not built yet", item.LastBuildText);
        var reopened = again.Editor!;
        Assert.Equal("CC BY-NC", reopened.License);
        Assert.Equal("A day at the beach.", reopened.Description);
        Assert.Equal("Testers", reopened.Credits);
        Assert.Equal("Load the scene.", reopened.Instructions);
        Assert.Equal("https://example.invalid", reopened.PromotionalLink);
    }

    [Fact]
    public void The_project_list_shows_the_last_build_version()
    {
        var store = new PackageProjectStore(_data);
        var project = PackageProject.New(When);
        project.Creator = "Wren";
        project.PackageName = "Beach";
        project.LastBuildVersion = 4;
        store.Save(project, When);

        var section = Section();
        section.OnActivated();

        Assert.Equal("Last built as version 4", Assert.Single(section.Projects).LastBuildText);
        Assert.Equal("Builds as Wren.Beach.5.var", section.Editor!.FullNameText);
    }

    [Fact]
    public void Names_are_checked_against_VaMs_rules_and_the_licence_comes_from_VaMs_list()
    {
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;

        Assert.NotNull(editor.CreatorError);
        editor.Creator = "Wren.Two";
        Assert.Contains("dots", editor.CreatorError);
        Assert.False(editor.NamesAreValid);
        Assert.Equal("Fill in a valid creator and package name.", editor.FullNameText);
        editor.Creator = "Wren";
        editor.PackageName = "Beach:Day";
        Assert.Null(editor.CreatorError);
        Assert.NotNull(editor.PackageNameError);
        editor.PackageName = "Beach_Day";
        Assert.True(editor.NamesAreValid);

        Assert.Equal(PackageLicenses.All, editor.Licenses);
        Assert.Equal("FC", editor.License);
        editor.License = "PC EA";
        Assert.Contains("early access", editor.LicenseDescription);
    }

    [Fact]
    public async Task The_picker_loads_folders_when_opened_and_a_ticked_folder_includes_files_added_later()
    {
        Content();
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;

        Assert.Equal(["Custom", "Saves"], editor.Roots.Select(r => r.Name));
        var saves = editor.Roots[1];
        Assert.True(saves.Children.Single().IsPlaceholder); // nothing read until opened
        var wren = await Find(editor, "Saves/scene/Wren");
        await Open(editor, wren);
        Assert.Equal(["Beach.jpg", "Beach.json", "Other.json"], wren.Children.Select(c => c.Name));

        wren.IsChecked = true;
        await editor.LastWork;
        Assert.All(wren.Children, c => Assert.True(c.IsChecked));
        Assert.Equal(["Saves/scene/Wren"], editor.Project.Folders);
        Assert.Equal("3 files in the package now", editor.IncludedSummary);
        // The folders above show half-ticked: something inside them is in.
        Assert.Null((await Find(editor, "Saves/scene")).CheckState);
        Assert.False(editor.Roots[0].CheckState);
        Assert.True(wren.CheckState);

        // Untick one file: left out, the folder stays a folder.
        wren.Children.Single(c => c.Name == "Other.json").IsChecked = false;
        await editor.LastWork;
        Assert.Equal(["Saves/scene/Wren/Other.json"], editor.Project.Excluded);
        Assert.Equal(["Saves/scene/Wren", "Saves/scene/Wren/Other.json"], editor.Included.Select(i => i.Path));

        // A file added later is in.
        Write("Saves/scene/Wren/Later.json", "{}");
        var reopened = Section();
        reopened.OnActivated();
        var resolved = ProjectFiles.Resolve(reopened.Editor!.Project, _vam);
        Assert.Contains("Saves/scene/Wren/Later.json", resolved.Files);
        Assert.DoesNotContain("Saves/scene/Wren/Other.json", resolved.Files);
    }

    [Fact]
    public async Task Ticking_a_scene_offers_its_local_files_and_unticked_ones_stay_out()
    {
        Content();
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        var scene = await Find(editor, "Saves/scene/Wren/Beach.json");
        Assert.True(scene.OffersUses);

        scene.IsChecked = true;
        await editor.LastWork;

        var offer = editor.Offer!;
        Assert.Equal("Beach.json uses 4 local files", offer.Title);
        Assert.Equal(
            ["Custom/Atom/Person/Morphs/female/Wren/Smile.vmb", "Custom/Atom/Person/Morphs/female/Wren/Smile.vmi", "Custom/Atom/Person/Textures/Wren/faceD.png", "Saves/scene/Wren/Beach.jpg"],
            offer.Files.Select(f => f.Path));
        Assert.All(offer.Files, f => Assert.True(f.IsChecked));
        Assert.Equal("Add 4 files", offer.AddText);

        offer.Files.Single(f => f.Path.EndsWith("faceD.png")).IsChecked = false;
        Assert.Equal("Add 3 files", offer.AddText);
        offer.AddCommand.Execute(null);
        await editor.LastWork;

        Assert.Null(editor.Offer);
        Assert.Equal(
            ["Saves/scene/Wren/Beach.json", "Custom/Atom/Person/Morphs/female/Wren/Smile.vmb", "Custom/Atom/Person/Morphs/female/Wren/Smile.vmi", "Saves/scene/Wren/Beach.jpg"],
            editor.Project.Files);
        Assert.False(editor.IsIncluded("Custom/Atom/Person/Textures/Wren/faceD.png"));
        Assert.Equal("4 files in the package now", editor.IncludedSummary);
    }

    [Fact]
    public async Task Skip_adds_nothing_and_files_already_in_the_project_are_not_offered_again()
    {
        Content();
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.SetIncluded("Custom/Atom/Person", isFolder: true, include: true);

        editor.SetIncluded("Saves/scene/Wren/Beach.json", isFolder: false, include: true);
        await editor.LastWork;
        Assert.Equal(["Saves/scene/Wren/Beach.jpg"], editor.Offer!.Files.Select(f => f.Path));

        editor.Offer.SkipCommand.Execute(null);
        Assert.Null(editor.Offer);
        Assert.Equal(["Saves/scene/Wren/Beach.json"], editor.Project.Files);
    }

    [Fact]
    public async Task Search_lists_matching_files_and_folders_with_checkboxes()
    {
        Content();
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;

        editor.SearchText = "smile";
        await editor.LastWork;

        Assert.True(editor.ShowSearch);
        Assert.Equal(["Custom/Atom/Person/Morphs/female/Wren/Smile.vmb", "Custom/Atom/Person/Morphs/female/Wren/Smile.vmi"],
            editor.SearchResults.Select(r => r.Path).Order(StringComparer.Ordinal));
        Assert.Equal("2 found", editor.SearchStatus);

        editor.SearchResults.First().IsChecked = true;
        Assert.Single(editor.Project.Files);

        editor.SearchText = "";
        await editor.LastWork;
        Assert.False(editor.ShowSearch);
        Assert.Empty(editor.SearchResults);
    }

    [Fact]
    public async Task Removing_a_line_from_the_project_list_takes_it_out()
    {
        Content();
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.SetIncluded("Saves/scene/Wren", isFolder: true, include: true);
        editor.SetIncluded("Saves/scene/Wren/Other.json", isFolder: false, include: false);
        await editor.LastWork;

        editor.RemoveIncludedCommand.Execute(editor.Included.Single(i => i.Role == IncludedItemViewModel.Excluded));
        Assert.Empty(editor.Project.Excluded);
        Assert.True(editor.IsIncluded("Saves/scene/Wren/Other.json"));

        editor.RemoveIncludedCommand.Execute(editor.Included.Single());
        await editor.LastWork;
        Assert.Empty(editor.Project.Folders);
        Assert.Equal("Nothing included yet.", editor.IncludedSummary);
    }

    [Fact]
    public async Task Clicking_a_half_ticked_folder_includes_all_of_it()
    {
        Content();
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.SetIncluded("Saves/scene/Wren/Other.json", isFolder: false, include: true);
        var wren = await Find(editor, "Saves/scene/Wren");
        Assert.Null(wren.CheckState);

        // What WPF writes for a click on a half-ticked box that isn't three-state.
        wren.CheckState = false;

        Assert.True(wren.CheckState);
        Assert.Equal(["Saves/scene/Wren"], editor.Project.Folders);
        Assert.Empty(editor.Project.Files);
        // A click on a ticked folder still unticks it.
        wren.CheckState = false;
        Assert.False(wren.CheckState);
        Assert.Empty(editor.Project.Folders);
    }

    [Fact]
    public async Task A_left_out_folder_is_not_half_ticked_and_its_parent_is()
    {
        Content();
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.SetIncluded("Saves/scene", isFolder: true, include: true);
        editor.SetIncluded("Saves/scene/Wren", isFolder: true, include: false);

        Assert.False((await Find(editor, "Saves/scene/Wren")).CheckState);
        Assert.True((await Find(editor, "Saves/scene")).CheckState);
        Assert.Null(editor.Roots.Single(r => r.Name == "Saves").CheckState);
        Assert.False(editor.HasIncludedInside("Saves/scene/Wren"));
        Assert.True(editor.HasIncludedInside("Saves"));
    }

    [Fact]
    public async Task An_offer_for_a_scene_unticked_before_it_arrives_is_dropped_and_a_later_tick_replaces_it()
    {
        Content();
        Write("Saves/scene/Wren/Night.json", """{ "a": "Custom/Atom/Person/Textures/Wren/faceD.png" }""");
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;

        editor.SetIncluded("Saves/scene/Wren/Beach.json", isFolder: false, include: true);
        var first = editor.LastWork;
        editor.SetIncluded("Saves/scene/Wren/Beach.json", isFolder: false, include: false);
        await first;
        await editor.LastWork;
        Assert.Null(editor.Offer);

        editor.SetIncluded("Saves/scene/Wren/Beach.json", isFolder: false, include: true);
        var beach = editor.LastWork;
        editor.SetIncluded("Saves/scene/Wren/Night.json", isFolder: false, include: true);
        await beach;
        await editor.LastWork;
        Assert.Equal("Saves/scene/Wren/Night.json", editor.Offer!.Source);

        // Unticking the scene whose offer shows takes the offer away.
        editor.SetIncluded("Saves/scene/Wren/Night.json", isFolder: false, include: false);
        Assert.Null(editor.Offer);
    }

    [Fact]
    public async Task Removing_an_included_folder_takes_its_left_out_parts_with_it()
    {
        Content();
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        editor.SetIncluded("Saves/scene/Wren", isFolder: true, include: true);
        editor.SetIncluded("Saves/scene/Wren/Other.json", isFolder: false, include: false);

        editor.RemoveIncludedCommand.Execute(editor.Included.Single(i => i.Role == IncludedItemViewModel.Folder));
        await editor.LastWork;

        Assert.Empty(editor.Project.Folders);
        Assert.Empty(editor.Project.Excluded);
        Assert.Empty(editor.Included);
    }

    [Fact]
    public async Task Search_stops_at_its_limit_and_a_new_search_cancels_the_last()
    {
        for (var i = 0; i < 505; i++)
            Write($"Custom/Atom/Person/Textures/Many/tex{i:000}.png");
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;

        editor.SearchText = "tex";
        await editor.LastWork;
        Assert.Equal(500, editor.SearchResults.Count);
        Assert.Equal("Showing the first 500", editor.SearchStatus);

        editor.SearchText = "tex00";
        var cancelled = editor.LastWork;
        editor.SearchText = "tex504";
        await cancelled;
        await editor.LastWork;
        Assert.Equal(["Custom/Atom/Person/Textures/Many/tex504.png"], editor.SearchResults.Select(r => r.Path));
        Assert.Equal("1 found", editor.SearchStatus);
    }

    [Fact]
    public void Typed_names_are_saved_after_a_moment_and_a_second_project_for_the_same_package_is_warned_about()
    {
        var section = Section();
        section.NewProjectCommand.Execute(null);
        var first = section.Editor!;
        first.Creator = "Wren";
        first.PackageName = "Beach";
        Assert.Equal("Wren.Beach", section.SelectedProject!.Name); // the list follows at once
        var path = new PackageProjectStore(_data).PathOf(first.Project.Id);
        Assert.DoesNotContain("Wren", File.ReadAllText(path)); // not saved yet: typing goes on

        section.NewProjectCommand.Execute(null); // opening another project saves the first
        Assert.Contains("\"creator\": \"Wren\"", File.ReadAllText(path));
        var second = section.Editor!;
        Assert.Null(second.DuplicateWarning);
        second.Creator = "wren";
        second.PackageName = "BEACH";
        Assert.Contains("also builds wren.BEACH", second.DuplicateWarning); // names match case-insensitively
        Assert.True(second.HasDuplicateWarning);
        second.PackageName = "Night";
        Assert.False(second.HasDuplicateWarning);
    }

    [Fact]
    public void Delete_asks_first_and_sends_the_project_to_the_Recycle_Bin()
    {
        var bin = new FakeBin();
        var section = Section(bin);
        section.NewProjectCommand.Execute(null);
        section.NewProjectCommand.Execute(null);
        Assert.Equal(2, section.Projects.Count);

        section.DeleteProjectCommand.Execute(null);
        Assert.True(section.ConfirmingDelete);
        Assert.Empty(bin.Sent);
        section.ConfirmDeleteCommand.Execute(null);

        Assert.Single(section.Projects);
        Assert.Single(bin.Sent);
        Assert.NotNull(section.SelectedProject);
        Assert.Contains("Recycle Bin", section.Notice);
    }

    [Fact]
    public void Deleting_a_project_that_was_just_edited_does_not_write_it_back()
    {
        var section = Section(new FakeBin());
        section.NewProjectCommand.Execute(null);
        section.NewProjectCommand.Execute(null);
        var editor = section.Editor!;
        var path = new PackageProjectStore(_data).PathOf(editor.Project.Id);
        Assert.True(File.Exists(path));
        editor.Creator = "Wren"; // typed, not saved yet

        section.DeleteProjectCommand.Execute(null);
        section.ConfirmDeleteCommand.Execute(null);
        editor.Flush(); // the save its typing asked for

        Assert.False(File.Exists(path));
        Assert.NotEqual(editor.Project.Id, section.Editor!.Project.Id);
        Assert.Single(new PackageProjectStore(_data).LoadAll().Projects);
    }

    [Fact]
    public void A_corrupt_project_shows_a_notice_and_the_rest_load()
    {
        var store = new PackageProjectStore(_data);
        store.Save(PackageProject.New(When), When);
        File.WriteAllText(Path.Combine(store.Folder, "broken.json"), "not json");

        var section = Section();
        section.OnActivated();

        Assert.Single(section.Projects);
        Assert.Contains("couldn't be read", section.Notice);
    }

    [Fact]
    public void Without_a_VaM_folder_the_picker_says_so()
    {
        var section = new PackageBuilderSectionViewModel(new PackageProjectStore(_data), () => null, () => When);
        section.NewProjectCommand.Execute(null);

        Assert.False(section.Editor!.HasVamRoot);
        Assert.Empty(section.Editor.Roots);
        Assert.Contains("Settings", section.Editor.IncludedSummary);
    }

    private sealed class FakeBin : IRecycleBin
    {
        public List<string> Sent { get; } = [];

        public void Send(string path)
        {
            Sent.Add(path);
            File.Delete(path);
        }
    }
}
