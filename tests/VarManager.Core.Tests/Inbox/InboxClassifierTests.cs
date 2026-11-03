using VarManager.Core.Index;
using VarManager.Core.Inbox;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Inbox;

public class InboxClassifierTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _inbox;
    private int _hashes;

    public InboxClassifierTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private InboxClassifier Classifier() => new(path =>
    {
        _hashes++;
        return VarManager.Core.Files.FileHash.Sha256(path);
    });

    private PackageIndex Scan()
    {
        var result = new LibraryScanner().FullScan(new ScanLocations(_addon, _archive, _inbox));
        return result.Index!;
    }

    private string ArchiveFolder(string creator, string? sub = null) =>
        Directory.CreateDirectory(Path.Combine(_archive, creator, sub ?? "")).FullName;

    private static string CopyTo(string file, string folder)
    {
        var target = Path.Combine(folder, Path.GetFileName(file));
        File.Copy(file, target);
        return target;
    }

    private InboxItem Classify(string inboxFile)
    {
        var index = Scan();
        return Classifier().Classify(index.ByPath(inboxFile)!, index);
    }

    [Fact]
    public void Same_name_and_hash_as_an_installed_file_is_a_duplicate()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 3).Build(_addon);
        var inbox = CopyTo(installed, _inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.Duplicate, item.Class);
        Assert.Equal(installed, item.Identical!.Path);
    }

    [Fact]
    public void A_duplicate_of_both_an_installed_and_an_archived_file_points_at_the_archive_copy()
    {
        var installed = new VarBuilder("Kestrel", "Hana", 3).Build(_addon);
        var archived = CopyTo(installed, ArchiveFolder("Kestrel"));
        var inbox = CopyTo(installed, _inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.Duplicate, item.Class);
        Assert.Equal(archived, item.Identical!.Path);
    }

    [Fact]
    public void A_file_identical_to_an_archived_re_upload_counts_as_a_duplicate()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 3);
        builder.Build(ArchiveFolder("Kestrel"));
        var reupload = builder.WithDescription("fixed thumbnail").Build(ArchiveFolder("Kestrel", Path.Combine("_reuploads", "2026-10-30")));
        var inbox = CopyTo(reupload, _inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.Duplicate, item.Class);
        Assert.True(item.Identical!.IsReupload);
        Assert.Equal(2, item.SameName.Count);
    }

    [Fact]
    public void Same_name_with_different_contents_is_a_re_upload()
    {
        new VarBuilder("Kestrel", "Hana", 3).Build(ArchiveFolder("Kestrel"));
        var inbox = new VarBuilder("Kestrel", "Hana", 3).WithDescription("silently re-uploaded").Build(_inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.Reupload, item.Class);
        Assert.Null(item.Identical);
        Assert.Single(item.SameName);
    }

    [Fact]
    public void A_different_size_is_a_re_upload_without_hashing()
    {
        new VarBuilder("Kestrel", "Hana", 3).Build(_addon);
        var inbox = new VarBuilder("Kestrel", "Hana", 3).AddTexture("extra", 4096).Build(_inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.Reupload, item.Class);
        Assert.Equal(0, _hashes);
    }

    [Fact]
    public void An_older_version_than_one_present_is_older()
    {
        new VarBuilder("Kestrel", "Hana", 5).Build(ArchiveFolder("Kestrel"));
        var inbox = new VarBuilder("Kestrel", "Hana", 3).Build(_inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.OlderVersion, item.Class);
        Assert.Equal(5, item.NewestPresent!.Version);
    }

    [Fact]
    public void A_newer_version_than_any_present_is_newer()
    {
        new VarBuilder("Kestrel", "Hana", 2).Build(_addon);
        new VarBuilder("kestrel", "hana", 1).Build(ArchiveFolder("Kestrel"));
        var inbox = new VarBuilder("Kestrel", "Hana", 3).Build(_inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.NewerVersion, item.Class);
        Assert.Equal(2, item.NewestPresent!.Version);
    }

    [Fact]
    public void A_package_seen_nowhere_else_is_new()
    {
        new VarBuilder("Velvet", "Noor", 1).Build(_addon);
        var inbox = new VarBuilder("Kestrel", "Hana", 1).Build(_inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.New, item.Class);
        Assert.Null(item.NewestPresent);
    }

    [Fact]
    public void A_file_name_that_does_not_parse_is_unrecognised()
    {
        var inbox = Path.Combine(_inbox, "not a package.var");
        File.Copy(new VarBuilder("Kestrel", "Hana", 1).Build(_addon), inbox);

        var item = Classify(inbox);

        Assert.Equal(InboxClass.Unrecognised, item.Class);
    }

    [Fact]
    public void Other_inbox_files_are_not_compared_with_each_other()
    {
        var a = new VarBuilder("Kestrel", "Hana", 1).Build(_inbox);
        new VarBuilder("Kestrel", "Hana", 2).Build(_inbox);

        var item = Classify(a);

        Assert.Equal(InboxClass.New, item.Class);
    }

    [Fact]
    public void Classify_all_lists_every_inbox_file_in_name_order()
    {
        new VarBuilder("Velvet", "Noor", 1).Build(_inbox);
        new VarBuilder("Kestrel", "Hana", 1).Build(_inbox);
        new VarBuilder("Kestrel", "Hana", 1).Build(_addon);

        var items = Classifier().ClassifyAll(Scan());

        Assert.Equal(["Kestrel.Hana.1.var", "Velvet.Noor.1.var"], items.Select(i => Path.GetFileName(i.Record.Path)));
        Assert.All(items, i => Assert.Equal(PackageLocation.Inbox, i.Record.Location));
    }
}
