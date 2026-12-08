using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>D16-2: notes on packages in the Library and Looks: detail pane, context menu, icon, filter and search.</summary>
public sealed class NotesTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\Archive";

    private readonly string _data = Path.Combine(Path.GetTempPath(), "vm-notes-" + Guid.NewGuid().ToString("N"));
    private readonly UserStore _user;
    private readonly LibrarySectionViewModel _library;

    public NotesTests()
    {
        _user = new UserStore(_data);
        _user.Load();
        _library = new LibrarySectionViewModel(new ListViewState(), () => Addon, user: _user);
        _library.Load(Index("Kestrel.Hana.1", "Velvet.Noor.1", "Gale.Bob.3"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_data))
            Directory.Delete(_data, recursive: true);
    }

    private static PackageIndex Index(params string[] installed) => new(installed.Select(n => Rec(n, PackageLocation.AddonPackages)));

    private static IndexRecord Rec(string fullName, PackageLocation location, string? folder = null)
    {
        var name = fullName.Split('.');
        var root = location == PackageLocation.Archive ? Path.Combine(Archive, name[0]) : folder is null ? Addon : Path.Combine(Addon, folder);
        return new IndexRecord
        {
            Path = Path.Combine(root, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
        };
    }

    private PackageRowViewModel Row(string package) => _library.Rows.Single(r => r.Package == package);

    private void Select(params string[] packages)
    {
        _library.Selection.Clear();
        _library.Selection.Select(packages.Select(Row));
    }

    private NoteEditorViewModel Pane(string package)
    {
        Select(package);
        return Assert.IsType<PackageDetailViewModel>(_library.Detail).NoteEditor!;
    }

    [Fact]
    public void A_note_written_in_the_detail_pane_is_saved_at_once_and_shows_on_the_row()
    {
        var editor = Pane("Hana");
        Assert.Equal("", editor.Text);
        Assert.False(editor.SaveCommand.CanExecute(null));

        editor.Text = "skin normal map missing, otherwise fine";
        Assert.True(editor.IsDirty);
        editor.SaveCommand.Execute(null);

        Assert.False(editor.IsDirty);
        Assert.True(Row("Hana").HasNote);
        Assert.Equal("skin normal map missing, otherwise fine", Row("Hana").Note);
        Assert.Contains("Note: skin normal map missing", Row("Hana").ToolTip);
        var reread = new UserStore(_data);
        reread.Load();
        Assert.Equal("skin normal map missing, otherwise fine", reread.Note("Kestrel.Hana", 1));
        Assert.False(Row("Noor").HasNote);
    }

    [Fact]
    public void The_detail_pane_edits_and_clears_the_note()
    {
        _user.SetNote([("Kestrel.Hana", 1)], "first");

        var editor = Pane("Hana");
        Assert.Equal("first", editor.Text);
        editor.Text = "second\nline two";
        editor.SaveCommand.Execute(null);
        Assert.Equal("second\nline two", Row("Hana").Note);
        Assert.Equal("second", Row("Hana").NoteLine);

        editor.ClearCommand.Execute(null);
        Assert.False(Row("Hana").HasNote);
        Assert.Equal("", editor.Text);
        Assert.Null(_user.Note("Kestrel.Hana", 1));
    }

    [Fact]
    public void The_context_menu_adds_a_note_to_every_selected_package_and_clears_it()
    {
        Select("Hana", "Noor");
        Assert.Equal("Add note\u2026", _library.EditNoteText);
        Assert.False(_library.ClearNoteCommand.CanExecute(null));

        _library.EditNoteCommand.Execute(null);
        var editor = _library.NoteEditor!;
        Assert.True(_library.IsNoteEditorOpen);
        Assert.Equal("Note for 2 packages", editor.Title);
        Assert.False(editor.CanBeVersionOnly);
        editor.Text = "check textures";
        editor.SaveCommand.Execute(null);

        Assert.False(_library.IsNoteEditorOpen);
        Assert.Equal("check textures", Row("Hana").Note);
        Assert.Equal("check textures", Row("Noor").Note);
        Assert.False(Row("Bob").HasNote);
        Assert.Equal("Edit note\u2026", _library.EditNoteText);

        Select("Hana", "Noor");
        _library.ClearNoteCommand.Execute(null);
        Assert.False(Row("Hana").HasNote);
        Assert.False(Row("Noor").HasNote);
    }

    [Fact]
    public void Editing_packages_with_different_notes_starts_empty_and_says_so()
    {
        _user.SetNote([("Kestrel.Hana", 1)], "one");
        _user.SetNote([("Velvet.Noor", 1)], "two");
        Select("Hana", "Noor");

        _library.EditNote();

        Assert.True(_library.NoteEditor!.IsMixed);
        Assert.Equal("", _library.NoteEditor.Text);
        Assert.NotNull(_library.NoteEditor.MixedText);
    }

    [Fact]
    public void Cancel_closes_the_editor_without_saving_and_a_new_selection_closes_it()
    {
        Select("Hana");
        _library.EditNote();
        _library.NoteEditor!.Text = "not saved";
        _library.NoteEditor.CancelCommand.Execute(null);

        Assert.False(_library.IsNoteEditorOpen);
        Assert.False(Row("Hana").HasNote);

        _library.EditNote();
        Select("Noor");
        Assert.False(_library.IsNoteEditorOpen);
    }

    [Fact]
    public void The_Has_note_filter_shows_only_packages_with_a_note_and_is_a_chip()
    {
        _user.SetNote([("Gale.Bob", 3)], "hair clips through");

        _library.NotesOnly = true;

        Assert.Equal(["Bob"], _library.Rows.Select(r => r.Package));
        Assert.Equal(1, _library.ActiveFilterCount);
        var chip = Assert.Single(_library.Chips);
        Assert.Equal("Has note", chip.Label);

        // A note added while filtering shows the package at once.
        _user.SetNote([("Kestrel.Hana", 1)], "new");
        Assert.Equal(["Bob", "Hana"], _library.Rows.Select(r => r.Package).Order());

        chip.Remove.Execute(null);
        Assert.False(_library.NotesOnly);
        Assert.Equal(3, _library.Rows.Count);
    }

    [Fact]
    public void Search_matches_the_note_text_too()
    {
        _user.SetNote([("Velvet.Noor", 1)], "Skin normal map missing");

        _library.SearchText = "normal map";
        Assert.Equal(["Noor"], _library.Rows.Select(r => r.Package));

        _library.SearchText = "velvet missing";
        Assert.Equal(["Noor"], _library.Rows.Select(r => r.Package));

        _library.SearchText = "Hana";
        Assert.Equal(["Hana"], _library.Rows.Select(r => r.Package));

        // A note saved while searching is found without retyping.
        _library.SearchText = "fine";
        Assert.Empty(_library.Rows);
        _user.SetNote([("Gale.Bob", 3)], "fine as is");
        Assert.Equal(["Bob"], _library.Rows.Select(r => r.Package));
    }

    [Fact]
    public void A_version_only_note_stays_on_its_version_and_the_shared_note_reaches_new_versions()
    {
        _library.AllVersions = true;
        _library.Load(Index("Kestrel.Hana.1", "Kestrel.Hana.2"));
        var v1 = _library.Rows.Single(r => r.Version == 1);
        var v2 = _library.Rows.Single(r => r.Version == 2);

        _library.Selection.Clear();
        _library.Selection.Select([v1]);
        var editor = Assert.IsType<PackageDetailViewModel>(_library.Detail).NoteEditor!;
        Assert.True(editor.CanBeVersionOnly);
        Assert.Equal("Only for v1", editor.VersionOnlyText);
        editor.Text = "v1 has a broken gloss map";
        editor.VersionOnly = true;
        editor.SaveCommand.Execute(null);

        Assert.True(v1.HasOwnNote);
        Assert.Equal("v1 has a broken gloss map", v1.Note);
        Assert.False(v2.HasNote);

        _user.SetNote([("Kestrel.Hana", 2)], "fine");
        _library.Load(Index("Kestrel.Hana.1", "Kestrel.Hana.2", "Kestrel.Hana.3"));
        Assert.Equal("v1 has a broken gloss map", _library.Rows.Single(r => r.Version == 1).Note);
        Assert.Equal("fine", _library.Rows.Single(r => r.Version == 3).Note);
    }

    [Fact]
    public void The_note_survives_a_rescan_where_the_package_was_archived_and_moved()
    {
        _user.SetNote([("Kestrel.Hana", 1)], "keep for later");

        // Rescanned: Hana archived, Noor moved to a subfolder, and a new Hana version installed.
        _library.ShowAllLocations = true;
        _library.Load(new PackageIndex(
        [
            Rec("Kestrel.Hana.1", PackageLocation.Archive),
            Rec("Kestrel.Hana.2", PackageLocation.AddonPackages, "Looks"),
            Rec("Velvet.Noor.1", PackageLocation.AddonPackages, "Looks"),
        ]));

        Assert.Equal("keep for later", Row("Hana").Note);
        _library.AllVersions = true;
        Assert.All(_library.Rows.Where(r => r.Package == "Hana"), r => Assert.Equal("keep for later", r.Note));
    }
}
