using VarManager.Core.Settings;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Settings;

public class FolderValidatorTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _archive;
    private readonly string _inbox;

    public FolderValidatorTests()
    {
        _vam = Directory.CreateDirectory(_temp.Combine("VaM")).FullName;
        Directory.CreateDirectory(Path.Combine(_vam, "AddonPackages"));
        _archive = Directory.CreateDirectory(_temp.Combine("VAM backup")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Downloads")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Valid_layout_passes_and_derives_the_VaM_folders()
    {
        var result = Validate(_vam, _archive, _inbox);

        Assert.True(result.IsValid);
        Assert.Equal(Path.Combine(_vam, "AddonPackages"), result.Vam!.AddonPackages);
        Assert.Equal(Path.Combine(_vam, "Saves"), result.Vam.Saves);
        Assert.Equal(Path.Combine(_vam, "Custom"), result.Vam.Custom);
    }

    [Fact]
    public void The_DAZ_library_is_optional_and_its_problem_never_blocks_scanning()
    {
        var daz = Directory.CreateDirectory(_temp.Combine("DAZ")).FullName;
        var ok = FolderValidator.Validate(new FolderSettings { VamRoot = _vam, DazLibrary = daz });
        Assert.Equal(daz, ok.DazLibrary);
        Assert.True(ok.IsValid);

        var missing = FolderValidator.Validate(new FolderSettings { VamRoot = _vam, DazLibrary = _temp.Combine("gone") });
        Assert.Equal("This folder doesn't exist.", missing.ProblemFor(FolderField.DazLibrary));
        Assert.Null(missing.DazLibrary);
        Assert.True(missing.IsValid);

        Assert.False(FolderValidator.Validate(new FolderSettings { DazLibrary = daz }).IsValid);
    }

    [Fact]
    public void The_To_be_deleted_folder_is_optional_and_kept_apart_from_the_others()
    {
        Assert.Null(Validate(_vam, _archive, _inbox).ToBeDeleted);
        var separate = Directory.CreateDirectory(_temp.Combine("To be deleted")).FullName;
        Assert.Equal(separate, FolderValidator.Validate(new FolderSettings { VamRoot = _vam, ArchiveRoot = _archive, ToBeDeletedFolder = separate }).ToBeDeleted);

        foreach (var inside in new[] { Path.Combine(_vam, "AddonPackages", "Trash"), Path.Combine(_archive, "Trash"), Path.Combine(_inbox, "Trash") })
        {
            Directory.CreateDirectory(inside);
            var result = FolderValidator.Validate(new FolderSettings { VamRoot = _vam, ArchiveRoot = _archive, InboxFolder = _inbox, ToBeDeletedFolder = inside });
            Assert.NotNull(result.ProblemFor(FolderField.ToBeDeleted));
            Assert.Null(result.ToBeDeleted);
        }
    }

    [Fact]
    public void The_Keep_folder_is_optional_and_kept_apart_from_the_others()
    {
        Assert.Null(Validate(_vam, _archive, _inbox).Keep);
        var separate = Directory.CreateDirectory(_temp.Combine("Keep")).FullName;
        Assert.Equal(separate, FolderValidator.Validate(new FolderSettings { VamRoot = _vam, ArchiveRoot = _archive, KeepFolder = separate }).Keep);

        var trash = Directory.CreateDirectory(_temp.Combine("Trash")).FullName;
        foreach (var inside in new[] { Path.Combine(_vam, "AddonPackages", "Keep"), Path.Combine(_archive, "Keep"), Path.Combine(_inbox, "Keep"), Path.Combine(trash, "Keep") })
        {
            Directory.CreateDirectory(inside);
            var result = FolderValidator.Validate(new FolderSettings { VamRoot = _vam, ArchiveRoot = _archive, InboxFolder = _inbox, ToBeDeletedFolder = trash, KeepFolder = inside });
            Assert.NotNull(result.ProblemFor(FolderField.Keep));
            Assert.Null(result.Keep);
        }
    }

    [Fact]
    public void Empty_settings_ask_only_for_the_VaM_folder()
    {
        var result = FolderValidator.Validate(new FolderSettings());

        Assert.False(result.IsValid);
        Assert.Equal("Choose your VaM folder.", result.ProblemFor(FolderField.VamRoot));
        Assert.Null(result.ProblemFor(FolderField.ArchiveRoot));
        Assert.Null(result.ProblemFor(FolderField.InboxFolder));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", "")]
    public void The_VaM_folder_alone_is_valid(string? archive, string? inbox)
    {
        var result = Validate(_vam, archive, inbox);

        Assert.True(result.IsValid);
        Assert.Null(result.ArchiveRoot);
        Assert.Null(result.InboxFolder);
    }

    [Fact]
    public void An_optional_folder_that_is_set_must_still_be_valid()
    {
        Assert.Equal("This folder doesn't exist.", Validate(_vam, _temp.Combine("gone"), null).ProblemFor(FolderField.ArchiveRoot));
        Assert.Contains("AddonPackages", Validate(_vam, null, Path.Combine(_vam, "AddonPackages")).ProblemFor(FolderField.InboxFolder) ?? "");
    }

    [Fact]
    public void Missing_folders_are_reported()
    {
        var result = Validate(_temp.Combine("nope"), _temp.Combine("gone"), _inbox);

        Assert.Equal("This folder doesn't exist.", result.ProblemFor(FolderField.VamRoot));
        Assert.Equal("This folder doesn't exist.", result.ProblemFor(FolderField.ArchiveRoot));
        Assert.Null(result.ProblemFor(FolderField.InboxFolder));
    }

    [Fact]
    public void A_folder_without_AddonPackages_is_not_a_VaM_folder()
    {
        var result = Validate(_inbox, _archive, _temp.Combine("VaM"));

        Assert.Contains("no AddonPackages", result.ProblemFor(FolderField.VamRoot));
        Assert.Null(result.Vam);
    }

    [Fact]
    public void Archive_inside_AddonPackages_is_rejected()
    {
        var inside = Directory.CreateDirectory(Path.Combine(_vam, "AddonPackages", "backup")).FullName;

        var result = Validate(_vam, inside, _inbox);

        Assert.Contains("inside AddonPackages", result.ProblemFor(FolderField.ArchiveRoot));
    }

    [Fact]
    public void Inbox_inside_AddonPackages_is_rejected_case_insensitively()
    {
        var inside = Directory.CreateDirectory(Path.Combine(_vam, "AddonPackages", "new")).FullName;

        var result = Validate(_vam, _archive, inside.ToUpperInvariant());

        Assert.Contains("inside AddonPackages", result.ProblemFor(FolderField.InboxFolder));
    }

    [Fact]
    public void Archive_that_contains_AddonPackages_is_rejected()
    {
        var result = Validate(_vam, _vam, _inbox);

        Assert.Equal("The archive can't contain AddonPackages.", result.ProblemFor(FolderField.ArchiveRoot));
    }

    [Fact]
    public void Inbox_and_archive_must_not_overlap()
    {
        var insideArchive = Directory.CreateDirectory(Path.Combine(_archive, "_incoming")).FullName;

        Assert.Contains("separate folders", Validate(_vam, _archive, insideArchive).ProblemFor(FolderField.InboxFolder));
        Assert.Contains("separate folders", Validate(_vam, _archive, _archive).ProblemFor(FolderField.InboxFolder));
    }

    [Fact]
    public void Paths_are_normalized()
    {
        var result = Validate($"  \"{_vam}{Path.DirectorySeparatorChar}\"  ", _archive, _inbox);

        Assert.True(result.IsValid);
        Assert.Equal(_vam, result.Vam!.Root);
    }

    [Fact]
    public void A_sibling_with_a_shared_prefix_is_not_inside()
    {
        Assert.False(FolderValidator.IsSameOrInside(@"C:\VaM\AddonPackages2", @"C:\VaM\AddonPackages"));
        Assert.True(FolderValidator.IsSameOrInside(@"C:\VaM\AddonPackages\x", @"c:\vam\addonpackages\"));
    }

    [Fact]
    public void Malformed_path_is_reported_not_thrown()
    {
        var result = Validate(_vam, "C:\\bad\0path", _inbox);

        Assert.Equal("This isn't a valid folder path.", result.ProblemFor(FolderField.ArchiveRoot));
    }

    private static FolderValidation Validate(string vam, string? archive, string? inbox) =>
        FolderValidator.Validate(new FolderSettings { VamRoot = vam, ArchiveRoot = archive, InboxFolder = inbox });
}
