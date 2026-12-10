using VarManager.Core.Builder;
using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Builder;

/// <summary>D17-2: package projects are saved per file in VarManagerData and survive a restart.</summary>
public sealed class PackageProjectTests : IDisposable
{
    private static readonly DateTimeOffset When = new(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();
    private readonly string _data;

    public PackageProjectTests()
    {
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private static PackageProject Sample()
    {
        var project = PackageProject.New(When);
        project.Creator = "Wren";
        project.PackageName = "Beach_Day";
        project.License = "CC BY-NC";
        project.Description = "A day at the beach.\nTwo people.";
        project.Credits = "Thanks to the testers";
        project.Instructions = "Load the scene.";
        project.PromotionalLink = "https://example.invalid/wren";
        project.Folders.Add("Custom/Atom/Person/Textures/Wren");
        project.Files.Add("Saves/scene/Wren/Beach.json");
        project.Excluded.Add("Custom/Atom/Person/Textures/Wren/old.png");
        return project;
    }

    [Fact]
    public void A_project_survives_a_restart_with_every_field_and_says_it_is_not_built_yet()
    {
        var store = new PackageProjectStore(_data);
        var saved = Sample();
        store.Save(saved, When.AddMinutes(5));

        Assert.True(File.Exists(Path.Combine(_data, "PackageProjects", saved.Id + ".json")));

        var load = new PackageProjectStore(_data).LoadAll();
        Assert.Empty(load.Problems);
        var project = Assert.Single(load.Projects);
        Assert.Equal(saved.Id, project.Id);
        Assert.Equal("Wren", project.Creator);
        Assert.Equal("Beach_Day", project.PackageName);
        Assert.Equal("CC BY-NC", project.License);
        Assert.Equal("A day at the beach.\nTwo people.", project.Description);
        Assert.Equal("Thanks to the testers", project.Credits);
        Assert.Equal("Load the scene.", project.Instructions);
        Assert.Equal("https://example.invalid/wren", project.PromotionalLink);
        Assert.Equal(["Custom/Atom/Person/Textures/Wren"], project.Folders);
        Assert.Equal(["Saves/scene/Wren/Beach.json"], project.Files);
        Assert.Equal(["Custom/Atom/Person/Textures/Wren/old.png"], project.Excluded);
        Assert.Equal(When.AddMinutes(5), project.Modified);
        Assert.Null(project.LastBuildVersion);
        Assert.Equal("Not built yet", project.LastBuildText);
        Assert.Equal(PackageProject.CurrentSchemaVersion, project.SchemaVersion);
    }

    [Fact]
    public void The_last_build_version_is_kept_and_listed()
    {
        var store = new PackageProjectStore(_data);
        var project = Sample();
        project.LastBuildVersion = 3;
        project.LastBuilt = When;
        store.Save(project, When);

        var loaded = Assert.Single(store.LoadAll().Projects);
        Assert.Equal(3, loaded.LastBuildVersion);
        Assert.Equal(When, loaded.LastBuilt);
        Assert.Equal("Last built as version 3", loaded.LastBuildText);
    }

    [Fact]
    public void Saving_again_keeps_the_previous_save_as_bak_and_fields_from_a_newer_version()
    {
        var store = new PackageProjectStore(_data);
        var project = Sample();
        store.Save(project, When);
        var path = store.PathOf(project.Id);
        // A newer app version added a field.
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"creator\"", "\"futureField\": 42,\n  \"creator\""));

        var loaded = Assert.Single(store.LoadAll().Projects);
        loaded.Credits = "changed";
        store.Save(loaded, When.AddHours(1));

        Assert.True(File.Exists(path + ".bak"));
        Assert.Contains("futureField", File.ReadAllText(path));
        Assert.Equal("changed", Assert.Single(store.LoadAll().Projects).Credits);
    }

    [Fact]
    public void A_corrupt_project_falls_back_to_its_previous_save_and_never_crashes()
    {
        var store = new PackageProjectStore(_data);
        var project = Sample();
        store.Save(project, When);
        project.Credits = "second save";
        store.Save(project, When.AddMinutes(1));
        File.WriteAllText(store.PathOf(project.Id), "{ this is not json");

        var load = store.LoadAll();

        var loaded = Assert.Single(load.Projects);
        Assert.Equal("Thanks to the testers", loaded.Credits); // the .bak
        var problem = Assert.Single(load.Problems);
        Assert.Contains("previous save", problem.Message);
        Assert.NotEmpty(Directory.GetFiles(store.Folder, "*.corrupt-*"));
    }

    [Fact]
    public void A_project_with_no_readable_copy_is_reported_and_its_file_kept()
    {
        var store = new PackageProjectStore(_data);
        Directory.CreateDirectory(store.Folder);
        File.WriteAllText(Path.Combine(store.Folder, "broken.json"), "[1, 2");
        store.Save(Sample(), When);

        var load = store.LoadAll();

        Assert.Single(load.Projects);
        var problem = Assert.Single(load.Problems);
        Assert.Equal("broken", problem.Id);
        Assert.Contains("couldn't be read", problem.Message);
        // Never deleted: the unreadable file was moved aside, not removed.
        Assert.Single(Directory.GetFiles(store.Folder, "broken.json.corrupt-*"));
    }

    [Fact]
    public void Null_and_blank_list_entries_in_a_hand_edited_file_are_dropped()
    {
        var store = new PackageProjectStore(_data);
        Directory.CreateDirectory(store.Folder);
        File.WriteAllText(store.PathOf("hand"), """{ "schemaVersion": 1, "creator": null, "folders": [null, "Saves/scene", ""], "files": null, "excluded": [null] }""");

        var project = Assert.Single(store.LoadAll().Projects);

        Assert.Equal(["Saves/scene"], project.Folders);
        Assert.Empty(project.Files);
        Assert.Empty(project.Excluded);
        Assert.Equal("", project.Creator);
        Assert.True(ProjectFiles.IsIncluded(project, "Saves/scene/a.json"));
        Assert.False(ProjectFiles.IsIncluded(new PackageProject { Folders = [null!], Files = [null!], Excluded = [null!] }, "Saves/a.json"));
    }

    [Fact]
    public void An_empty_or_missing_folder_loads_no_projects()
    {
        var load = new PackageProjectStore(_data).LoadAll();
        Assert.Empty(load.Projects);
        Assert.Empty(load.Problems);
    }

    [Fact]
    public void Delete_sends_the_file_and_its_bak_to_the_recycle_bin()
    {
        var bin = new FakeBin();
        var store = new PackageProjectStore(_data, bin);
        var project = Sample();
        store.Save(project, When);
        store.Save(project, When);

        Assert.True(store.Delete(project.Id));

        Assert.Equal([store.PathOf(project.Id) + DataFile.BackupSuffix, store.PathOf(project.Id)], bin.Sent);
        Assert.False(new PackageProjectStore(_data).Delete(project.Id)); // no Recycle Bin: nothing happens
    }

    [Theory]
    [InlineData("Wren", null)]
    [InlineData("Wren_Studio-2", null)]
    [InlineData("Wren Studio", null)]
    [InlineData("", "empty")]
    [InlineData("   ", "empty")]
    [InlineData("Wren.Studio", "dots")]
    [InlineData(" Wren", "space")]
    [InlineData("Wren/Two", "can't contain any of")]
    [InlineData("Wren?", "can't contain any of")]
    [InlineData("Wren\u0001", "doesn't allow")]
    public void Names_follow_VaMs_rules(string value, string? problem)
    {
        var error = PackageNameRules.Check(value, "creator");
        if (problem is null)
            Assert.Null(error);
        else
            Assert.Contains(problem, error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(error is null, PackageNameRules.Check(value, "package name") is null);
    }

    [Fact]
    public void The_licences_are_VaMs_list()
    {
        Assert.Equal(["FC", "CC BY", "CC BY-SA", "CC BY-ND", "CC BY-NC", "CC BY-NC-SA", "CC BY-NC-ND", "PC", "PC EA", "Questionable"], PackageLicenses.All);
        Assert.All(PackageLicenses.All, l => Assert.NotEmpty(PackageLicenses.Describe(l)));
        Assert.Contains(PackageLicenses.Default, PackageLicenses.All);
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
