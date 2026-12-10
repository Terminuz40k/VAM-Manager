using VarManager.Core.Builder;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Builder;

/// <summary>D17-2: a project's folders are read when it is resolved, so files added later are included.</summary>
public sealed class ProjectFilesTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _vam;

    public ProjectFilesTests()
    {
        _vam = _temp.Combine("VaM");
    }

    public void Dispose() => _temp.Dispose();

    private void Write(string relative, string text = "x")
    {
        var path = Path.Combine(_vam, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Including_a_folder_includes_files_added_to_it_later()
    {
        Write("Custom/Atom/Person/Textures/Wren/faceD.png");
        var project = PackageProject.New(DateTimeOffset.Now);
        project.Folders.Add("Custom/Atom/Person/Textures/Wren");

        Assert.Equal(["Custom/Atom/Person/Textures/Wren/faceD.png"], ProjectFiles.Resolve(project, _vam).Files);

        // Added after the project was saved, including in a new subfolder.
        Write("Custom/Atom/Person/Textures/Wren/torsoD.png");
        Write("Custom/Atom/Person/Textures/Wren/Extra/limbsD.png");
        var store = new PackageProjectStore(_temp.Combine("VarManagerData"));
        store.Save(project, DateTimeOffset.Now);
        var reopened = Assert.Single(store.LoadAll().Projects);

        Assert.Equal(
            ["Custom/Atom/Person/Textures/Wren/Extra/limbsD.png", "Custom/Atom/Person/Textures/Wren/faceD.png", "Custom/Atom/Person/Textures/Wren/torsoD.png"],
            ProjectFiles.Resolve(reopened, _vam).Files);
    }

    [Fact]
    public void Excluded_files_and_folders_stay_out_and_single_files_count_once()
    {
        Write("Saves/scene/Wren/Beach.json", "{}");
        Write("Saves/scene/Wren/Beach.jpg");
        Write("Saves/scene/Wren/old/Beach.json", "{}");
        Write("Saves/scene/Wren/notes.txt");
        var project = PackageProject.New(DateTimeOffset.Now);
        project.Folders.Add("Saves/scene/Wren");
        project.Files.Add("Saves/scene/Wren/Beach.json");
        project.Excluded.Add("Saves/scene/Wren/old");
        project.Excluded.Add("saves/scene/wren/notes.txt");

        var resolved = ProjectFiles.Resolve(project, _vam);

        Assert.Equal(["Saves/scene/Wren/Beach.jpg", "Saves/scene/Wren/Beach.json"], resolved.Files);
        Assert.Empty(resolved.Missing);
    }

    [Fact]
    public void Files_and_folders_that_are_gone_are_listed_as_missing_and_paths_outside_Custom_and_Saves_are_ignored()
    {
        var project = PackageProject.New(DateTimeOffset.Now);
        project.Folders.Add("Custom/Hair/Gone");
        project.Files.Add("Saves/scene/Gone.json");
        project.Files.Add("AddonPackages/Some.Package.1.var");
        project.Files.Add("../outside.txt");

        var resolved = ProjectFiles.Resolve(project, _vam);

        Assert.Empty(resolved.Files);
        Assert.Equal(["Custom/Hair/Gone", "Saves/scene/Gone.json"], resolved.Missing);
    }

    [Fact]
    public void Ticks_and_unticks_keep_folders_as_folders_and_left_out_parts_as_exclusions()
    {
        var project = PackageProject.New(DateTimeOffset.Now);
        ProjectFiles.Include(project, "Saves/scene/Wren/Beach.json", isFolder: false);
        ProjectFiles.Include(project, "Saves/scene/Wren", isFolder: true);
        // The folder takes over the file ticked inside it.
        Assert.Equal(["Saves/scene/Wren"], project.Folders);
        Assert.Empty(project.Files);

        ProjectFiles.Exclude(project, "Saves/scene/Wren/old", isFolder: true);
        Assert.Equal(["Saves/scene/Wren/old"], project.Excluded);
        Assert.False(ProjectFiles.IsIncluded(project, "Saves/scene/Wren/old/a.json"));
        Assert.True(ProjectFiles.IsIncluded(project, "Saves/scene/Wren/new.json"));

        // A file ticked inside a left-out folder counts on its own; so does a folder.
        ProjectFiles.Include(project, "Saves/scene/Wren/old/keep.json", isFolder: false);
        ProjectFiles.Include(project, "Saves/scene/Wren/old/Keep", isFolder: true);
        Assert.True(ProjectFiles.IsIncluded(project, "Saves/scene/Wren/old/keep.json"));
        Assert.True(ProjectFiles.IsIncluded(project, "Saves/scene/Wren/old/Keep/x.png"));
        Assert.False(ProjectFiles.IsIncluded(project, "Saves/scene/Wren/old/b.json"));

        // Unticking the outer folder takes everything under it out, leaving no stray exclusions.
        ProjectFiles.Exclude(project, "Saves/scene/Wren", isFolder: true);
        Assert.Empty(project.Folders);
        Assert.Empty(project.Files);
        Assert.Empty(project.Excluded);
    }

    [Theory]
    [InlineData("Custom\\Hair\\x.vam", "Custom/Hair/x.vam")]
    [InlineData("/Saves/scene/./a.json/", "Saves/scene/a.json")]
    [InlineData("Saves/../../etc", "etc")]
    [InlineData("Custom/Atom/../Hair/x.vam", "Custom/Hair/x.vam")]
    [InlineData(null, "")]
    public void Paths_are_normalized(string? path, string expected) =>
        Assert.Equal(expected, ProjectFiles.Normalize(path));

    [Theory]
    [InlineData("Saves/../../etc/x.png", false)]
    [InlineData("Custom/../AddonPackages/x.var", false)]
    [InlineData("Custom/Atom/../../Saves/x.json", true)]
    [InlineData("../Custom/x.png", true)]
    public void A_resolved_path_is_allowed_only_under_Custom_or_Saves(string path, bool allowed) =>
        Assert.Equal(allowed, ProjectFiles.IsAllowed(ProjectFiles.Normalize(path)));
}
