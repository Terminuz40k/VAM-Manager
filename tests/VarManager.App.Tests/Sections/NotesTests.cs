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

    [Fact]
    public void The_list_editor_stays_open_when_the_list_is_re_sorted_or_reapplied()
    {
        Select("Hana", "Noor");
        _library.EditNote();
        _library.NoteEditor!.Text = "typing";

        _library.SortBy(LibrarySectionViewModel.SizeColumn);
        _library.SortBy(LibrarySectionViewModel.PackageColumn);
        _user.SetFavorite(["Gale.Bob"], true);

        Assert.True(_library.IsNoteEditorOpen);
        Assert.Equal("typing", _library.NoteEditor!.Text);
    }

    [Fact]
    public void A_new_selection_saves_what_was_typed_in_the_list_editor()
    {
        Select("Hana", "Noor");
        _library.EditNote();
        _library.NoteEditor!.Text = "typed, then clicked elsewhere";

        Select("Bob");

        Assert.False(_library.IsNoteEditorOpen);
        Assert.Equal("typed, then clicked elsewhere", Row("Hana").Note);
        Assert.Equal("typed, then clicked elsewhere", Row("Noor").Note);
        Assert.False(Row("Bob").HasNote);
    }

    [Fact]
    public void Leaving_an_editor_opened_on_different_notes_saves_nothing_and_says_so()
    {
        _user.SetNote([("Kestrel.Hana", 1)], "one");
        _user.SetNote([("Velvet.Noor", 1)], "two");
        Select("Hana", "Noor");
        _library.EditNote();
        _library.NoteEditor!.Text = "would replace both";

        Select("Bob");

        Assert.False(_library.IsNoteEditorOpen);
        Assert.Equal("one", _user.Note("Kestrel.Hana", 1));
        Assert.Equal("two", _user.Note("Velvet.Noor", 1));
        Assert.Contains("Note not saved", _library.Notice);

        // The same with a filter hiding one of them; an explicit Save still replaces both.
        Select("Hana", "Noor");
        _library.EditNote();
        _library.NoteEditor!.Text = "would replace both";
        _library.SearchText = "Hana";
        Assert.Equal("two", _user.Note("Velvet.Noor", 1));

        _library.SearchText = "";
        Select("Hana", "Noor");
        _library.EditNote();
        _library.NoteEditor!.Text = "both now";
        _library.NoteEditor.SaveCommand.Execute(null);
        Assert.Equal("both now", _user.Note("Velvet.Noor", 1));
    }

    [Fact]
    public void Leaving_an_editor_opened_on_packages_with_the_same_note_saves()
    {
        _user.SetNote([("Kestrel.Hana", 1), ("Velvet.Noor", 1)], "same");
        Select("Hana", "Noor");
        _library.EditNote();
        _library.NoteEditor!.Text = "same, edited";

        Select("Bob");

        Assert.Equal("same, edited", _user.Note("Kestrel.Hana", 1));
        Assert.Equal("same, edited", _user.Note("Velvet.Noor", 1));
    }

    [Fact]
    public void A_filter_that_hides_an_edited_package_saves_and_closes_the_editor()
    {
        Select("Hana");
        _library.EditNote();
        _library.NoteEditor!.Text = "saved on the way out";

        _library.SearchText = "Noor";

        Assert.False(_library.IsNoteEditorOpen);
        Assert.Equal("saved on the way out", _user.Note("Kestrel.Hana", 1));
    }

    [Fact]
    public void Esc_cancels_without_saving_even_with_text_typed()
    {
        Select("Hana");
        _library.EditNote();
        _library.NoteEditor!.Text = "never mind";

        _library.NoteEditor.CancelCommand.Execute(null);
        Select("Noor");

        Assert.Null(_user.Note("Kestrel.Hana", 1));
    }

    [Fact]
    public void Moving_the_detail_pane_to_another_package_saves_the_typed_note()
    {
        var editor = Pane("Hana");
        editor.Text = "not saved by hand";

        Select("Noor");

        Assert.Equal("not saved by hand", _user.Note("Kestrel.Hana", 1));
        Assert.Equal("not saved by hand", Row("Hana").Note);
        Assert.False(Row("Noor").HasNote);
        Assert.Equal("", Assert.IsType<PackageDetailViewModel>(_library.Detail).NoteEditor!.Text);
    }

    [Fact]
    public void The_detail_pane_shows_a_note_changed_from_the_context_menu()
    {
        var pane = Pane("Hana");

        // The context menu works on the selection, which is the package the pane shows.
        _library.EditNote();
        _library.NoteEditor!.Text = "from the menu";
        _library.NoteEditor.SaveCommand.Execute(null);
        Assert.Same(pane, Assert.IsType<PackageDetailViewModel>(_library.Detail).NoteEditor);
        Assert.Equal("from the menu", pane.Text);
        Assert.False(pane.IsDirty);

        _library.ClearNote();
        Assert.Equal("", pane.Text);

        // Unsaved typing in the pane is left alone.
        pane.Text = "mine";
        _user.SetNote([("Kestrel.Hana", 1)], "from elsewhere");
        Assert.Equal("mine", pane.Text);
    }

    [Fact]
    public void Unreadable_packages_get_no_note_and_the_user_is_told()
    {
        _library.Load(new PackageIndex(
        [
            Rec("Kestrel.Hana.1", PackageLocation.AddonPackages),
            new IndexRecord { Path = Path.Combine(Addon, "broken.var"), Location = PackageLocation.AddonPackages, Unreadable = true, Reason = "Not a zip" },
        ]));
        var broken = _library.Rows.Single(r => r.IsUnreadable);
        _library.Selection.Clear();
        _library.Selection.Select([broken, Row("Hana")]);

        _library.EditNote();
        _library.NoteEditor!.Text = "note";
        _library.NoteEditor.SaveCommand.Execute(null);

        Assert.Equal("note", Row("Hana").Note);
        Assert.False(broken.HasNote);
        Assert.Contains("unreadable", _library.Notice);

        _library.Selection.Clear();
        _library.Selection.Select([broken]);
        _library.DismissNoticeCommand.Execute(null);
        _library.EditNote();
        _library.NoteEditor!.Text = "nope";
        _library.NoteEditor.SaveCommand.Execute(null);
        Assert.True(_library.IsNoteEditorOpen);
        Assert.Contains("can't have a note", _library.Notice);
    }
}
