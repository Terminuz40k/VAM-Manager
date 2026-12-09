using VarManager.Core.Bridge;
using VarManager.Core.Data;
using VarManager.Core.Index;
using VarManager.Core.Shared;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.User;

/// <summary>D16-2: notes on packages, kept in user.json by Creator.Package, optionally for one version only.</summary>
public class UserNoteTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string DataFolder => _temp.Combine("VarManagerData");

    private UserStore Store()
    {
        var store = new UserStore(DataFolder);
        store.Load();
        return store;
    }

    [Fact]
    public void A_note_is_saved_at_once_and_shows_on_every_version()
    {
        var store = Store();
        var reported = new List<IReadOnlyCollection<string>>();
        store.Changed += (_, ids) => reported.Add(ids);

        store.SetNote([("Kestrel.Hana", 1)], "  skin normal map missing,\r\notherwise fine  ");

        Assert.Equal(["Kestrel.Hana"], Assert.Single(reported));
        var reloaded = Store();
        Assert.Equal("skin normal map missing,\notherwise fine", reloaded.Note("kestrel.hana", 1));
        Assert.Equal("skin normal map missing,\notherwise fine", reloaded.Note("Kestrel.Hana", 2));
        Assert.Equal("skin normal map missing,\notherwise fine", reloaded.Note("Kestrel.Hana", null));
        Assert.False(reloaded.HasVersionNote("Kestrel.Hana", 1));
    }

    [Fact]
    public void A_version_only_note_shows_on_that_version_instead_of_the_shared_one()
    {
        var store = Store();
        store.SetNote([("Kestrel.Hana", 1)], "fine");

        store.SetNote([("Kestrel.Hana", 2)], "v2 lost its gloss map", versionOnly: true);

        var reloaded = Store();
        Assert.Equal("fine", reloaded.Note("Kestrel.Hana", 1));
        Assert.Equal("v2 lost its gloss map", reloaded.Note("Kestrel.Hana", 2));
        Assert.True(reloaded.HasVersionNote("Kestrel.Hana", 2));
        Assert.Equal("fine", reloaded.Note("Kestrel.Hana", 3));
        Assert.Equal("fine", reloaded.SharedNote("Kestrel.Hana"));
    }

    [Fact]
    public void Saving_for_every_version_replaces_a_version_only_note()
    {
        var store = Store();
        store.SetNote([("Kestrel.Hana", 2)], "only v2", versionOnly: true);

        store.SetNote([("Kestrel.Hana", 2)], "every version now");

        Assert.False(store.HasVersionNote("Kestrel.Hana", 2));
        Assert.Equal("every version now", store.Note("Kestrel.Hana", 1));
        Assert.Equal("every version now", store.Note("Kestrel.Hana", 2));
    }

    [Fact]
    public void Clearing_removes_the_version_note_first_then_the_shared_one_and_leaves_no_record()
    {
        var store = Store();
        store.SetNote([("Kestrel.Hana", 1)], "shared");
        store.SetNote([("Kestrel.Hana", 2)], "own", versionOnly: true);

        store.ClearNote([("Kestrel.Hana", 2)]);
        Assert.Equal("shared", store.Note("Kestrel.Hana", 2));

        store.ClearNote([("Kestrel.Hana", 2)]);
        Assert.Null(Store().Note("Kestrel.Hana", 2));
        Assert.DoesNotContain("Kestrel.Hana", File.ReadAllText(Path.Combine(DataFolder, UserStore.FileName)));
    }

    [Fact]
    public void An_empty_note_clears()
    {
        var store = Store();
        store.SetNote([("Kestrel.Hana", 1), ("Gale.Bob", 3)], "check later");

        store.SetNote([("Kestrel.Hana", 1)], "   \r\n ");

        Assert.Null(store.Note("Kestrel.Hana", 1));
        Assert.Equal("check later", store.Note("Gale.Bob", 3));
    }

    [Fact]
    public void A_note_lives_beside_the_other_marks_and_does_not_disturb_them()
    {
        var store = Store();
        store.SetFavorite(["Kestrel.Hana"], true);
        store.AddTag(["Kestrel.Hana"], "blonde");
        store.SetNote([("Kestrel.Hana", 1)], "note");

        store.ClearNote([("Kestrel.Hana", 1)]);

        var reloaded = Store();
        Assert.True(reloaded.IsFavorite("Kestrel.Hana"));
        Assert.Equal(["blonde"], reloaded.Tags("Kestrel.Hana"));
        Assert.Null(reloaded.Note("Kestrel.Hana", 1));
    }

    [Fact]
    public void A_package_without_a_note_writes_no_note_fields()
    {
        var store = Store();
        store.SetFavorite(["Kestrel.Hana"], true);

        var json = File.ReadAllText(Path.Combine(DataFolder, UserStore.FileName));

        Assert.DoesNotContain("\"note\"", json);
        Assert.DoesNotContain("\"versionNotes\"", json);
    }

    [Fact]
    public void A_user_json_from_0_9_6_without_notes_loads_and_keeps_everything_when_a_note_is_added()
    {
        Directory.CreateDirectory(DataFolder);
        File.Copy(Path.Combine(FindRepoRoot(), "tests", "Fixtures", "Data", "0.9.6", UserStore.FileName), Path.Combine(DataFolder, UserStore.FileName));

        var store = new UserStore(DataFolder);
        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.Null(store.Note("Kestrel.Hana", 1));
        Assert.Null(store.Note("Gale.Bob", null));

        store.SetNote([("Kestrel.Hana", 1)], "added in a later version");

        var reloaded = Store();
        Assert.Equal("added in a later version", reloaded.Note("Kestrel.Hana", 1));
        Assert.Equal(["keep"], reloaded.Tags("Kestrel.Hana"));
        Assert.True(reloaded.IsHidden("Gale.Bob"));
        Assert.NotNull(reloaded.Disabled("Velvet.Noor.2"));
    }

    [Fact]
    public void Hand_edited_blank_notes_are_dropped_on_load()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(Path.Combine(DataFolder, UserStore.FileName), """
            { "schemaVersion": 1, "packages": { "Kestrel.Hana": { "note": "  ", "versionNotes": { "2": "", "3": " three " } } } }
            """);

        var store = Store();

        Assert.Null(store.Note("Kestrel.Hana", 1));
        Assert.False(store.HasVersionNote("Kestrel.Hana", 2));
        Assert.Equal("three", store.Note("Kestrel.Hana", 3));
    }

    [Fact]
    public void A_version_note_under_a_key_that_is_not_a_number_is_skipped_and_the_rest_loads()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(Path.Combine(DataFolder, UserStore.FileName), """
            { "schemaVersion": 1, "packages": {
                "Kestrel.Hana": { "favorite": true, "note": "shared", "versionNotes": { "latest": "typo", "02": "two" } },
                "Gale.Bob": { "rating": 3 } } }
            """);

        var store = new UserStore(DataFolder);
        var result = store.Load();

        Assert.Equal(DataFileLoadStatus.Loaded, result.Status);
        Assert.True(store.IsFavorite("Kestrel.Hana"));
        Assert.Equal(3, store.Rating("Gale.Bob"));
        Assert.Equal("two", store.Note("Kestrel.Hana", 2));
        Assert.Equal("shared", store.Note("Kestrel.Hana", 1));
        Assert.Contains(store.LoadWarnings, w => w.Contains("Kestrel.Hana") && w.Contains("latest"));

        // Saving keeps the odd key as it was, so a hand edit is never lost.
        store.SetRating(["Kestrel.Hana"], 2);
        Assert.Contains("\"latest\": \"typo\"", File.ReadAllText(Path.Combine(DataFolder, UserStore.FileName)));
    }

    [Fact]
    public void Two_keys_for_the_same_version_keep_both_notes()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(Path.Combine(DataFolder, UserStore.FileName), """
            { "schemaVersion": 1, "packages": {
                "Kestrel.Hana": { "versionNotes": { "02": "zero two", "2": "plain two", " 2": "spaced two", "+3": "three" } } } }
            """);

        var store = Store();

        // The plainly written key wins; "+3" alone becomes version 3.
        Assert.Equal("plain two", store.Note("Kestrel.Hana", 2));
        Assert.Equal("three", store.Note("Kestrel.Hana", 3));
        Assert.Equal(2, store.LoadWarnings.Count(w => w.Contains("version 2 already has one")));

        store.SetRating(["Kestrel.Hana"], 1);
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(DataFolder, UserStore.FileName)))!;
        var notes = saved["packages"]!["Kestrel.Hana"]!["versionNotes"]!;
        Assert.Equal("plain two", notes["2"]!.GetValue<string>());
        Assert.Equal("zero two", notes["02"]!.GetValue<string>());
        Assert.Equal("spaced two", notes[" 2"]!.GetValue<string>());
        Assert.Equal("three", notes["3"]!.GetValue<string>());
    }

    [Fact]
    public void Fields_from_a_newer_version_survive_a_load_and_save()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(Path.Combine(DataFolder, UserStore.FileName), """
            { "schemaVersion": 1,
              "packages": {
                "Kestrel.Hana": { "favorite": true, "futureGroup": { "type": "Hair", "since": 3 } },
                "Gale.Bob": { "futureFlag": true } },
              "futureRoot": [ 1, "two", { "three": 3 } ] }
            """);
        var store = Store();

        store.SetRating(["Kestrel.Hana"], 4);
        store.SetFavorite(["Velvet.Noor"], true);

        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(DataFolder, UserStore.FileName)))!;
        Assert.Equal("""{"type":"Hair","since":3}""", saved["packages"]!["Kestrel.Hana"]!["futureGroup"]!.ToJsonString());
        Assert.True(saved["packages"]!["Gale.Bob"]!["futureFlag"]!.GetValue<bool>());
        Assert.Equal("""[1,"two",{"three":3}]""", saved["futureRoot"]!.ToJsonString());
        // An entry holding only newer fields isn't "empty", so clearing a mark there keeps it.
        store.SetFavorite(["Gale.Bob"], false);
        Assert.True(Store().LoadResult is not null);
        Assert.Contains("futureFlag", File.ReadAllText(Path.Combine(DataFolder, UserStore.FileName)));
    }

    /// <summary>
    /// Notes are keyed by Creator.Package, not by file: a rescan, a new version, archiving or a move
    /// to another folder gives the same package id, so the note follows.
    /// </summary>
    [Fact]
    public void A_note_follows_the_package_through_rescans_new_versions_archiving_and_moves()
    {
        var addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        var archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        var v1 = new VarBuilder("Kestrel", "Hana", 1).Build(addon);
        var store = Store();

        var before = Scan(addon, archive);
        store.SetNote([(Single(before, "Kestrel.Hana.1").PackageId!, 1)], "normal map missing");

        // A new version, the old one archived and moved into a creator subfolder.
        new VarBuilder("Kestrel", "Hana", 2).Build(Directory.CreateDirectory(Path.Combine(addon, "Looks")).FullName);
        Directory.CreateDirectory(Path.Combine(archive, "Kestrel"));
        File.Move(v1, Path.Combine(archive, "Kestrel", Path.GetFileName(v1)));
        var after = new LibraryScanner().Refresh(before, Locations(addon, archive)).Index!;

        var reloaded = Store();
        var old = Single(after, "Kestrel.Hana.1");
        var latest = Single(after, "Kestrel.Hana.2");
        Assert.Equal(PackageLocation.Archive, old.Location);
        Assert.Equal("normal map missing", reloaded.Note(old.PackageId, old.Version));
        Assert.Equal("normal map missing", reloaded.Note(latest.PackageId, latest.Version));
    }

    [Fact]
    public void The_plugin_index_carries_the_note_for_each_version_and_the_plugin_reads_it()
    {
        var store = Store();
        store.SetNote([("Kestrel.Hana", 1)], "shared note");
        store.SetNote([("Kestrel.Hana", 2)], "v2 only", versionOnly: true);
        var look = new IndexContent { AppearancePresets = 1 };
        var index = new PackageIndex(
        [
            Rec(@"C:\VaM\AddonPackages\Kestrel.Hana.1.var", 1, look),
            Rec(@"C:\VaM\AddonPackages\Kestrel.Hana.2.var", 2, look),
            new IndexRecord
            {
                Path = @"C:\VaM\AddonPackages\Gale.Ivy.1.var", Location = PackageLocation.AddonPackages,
                FullName = "Gale.Ivy.1", Creator = "Gale", Package = "Ivy", Version = 1, Content = look,
            },
        ]);

        var file = BridgeExporter.Build(index, store, r => LookDetection.For(r, store));
        Assert.Equal(["shared note", "v2 only", null], file.Looks.OrderBy(l => l.Creator == "Gale").ThenBy(l => l.Version).Select(l => l.Note));

        var read = BridgeIndexReader.Parse(File.ReadAllText(BridgeExporter.Write(_temp.Combine("shared"), file)));
        Assert.Null(read.Error);
        Assert.Equal("v2 only", read.Looks.Single(l => l.FullName == "Kestrel.Hana.2").Note);
        Assert.Null(read.Looks.Single(l => l.FullName == "Gale.Ivy.1").Note);
    }

    private static IndexRecord Rec(string path, int version, IndexContent content) => new()
    {
        Path = path, Location = PackageLocation.AddonPackages, FullName = $"Kestrel.Hana.{version}",
        Creator = "Kestrel", Package = "Hana", Version = version, Size = 1000, Content = content,
    };

    private static IndexRecord Single(PackageIndex index, string fullName) =>
        Assert.Single(index.Records, r => string.Equals(r.FullName, fullName, StringComparison.OrdinalIgnoreCase));

    private PackageIndex Scan(string addon, string archive) => new LibraryScanner().FullScan(Locations(addon, archive)).Index!;

    private ScanLocations Locations(string addon, string archive) =>
        new(addon, archive, Directory.CreateDirectory(_temp.Combine("Inbox")).FullName);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root (VarManager.slnx) not found.");
    }
}
