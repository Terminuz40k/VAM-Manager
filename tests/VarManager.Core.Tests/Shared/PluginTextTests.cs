using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>D16-2: notes are shown as plain text in VaM's rich-text fields, capped in length.</summary>
public class PluginTextTests
{
    [Fact]
    public void Rich_text_tags_are_broken_so_they_show_as_typed()
    {
        var shown = PluginText.Note("<b>bold</b> <size=200>big</size>");

        Assert.DoesNotContain("<b>", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("<size", shown, StringComparison.Ordinal);
        Assert.Equal("<b>bold</b> <size=200>big</size>", shown.Replace("\u200B", ""));
    }

    [Fact]
    public void A_long_note_is_cut_with_an_ellipsis()
    {
        var shown = PluginText.Note(new string('a', 800));

        Assert.Equal(PluginText.MaxNoteLength + 1, shown.Length);
        Assert.EndsWith("\u2026", shown, StringComparison.Ordinal);
        Assert.Equal("short", PluginText.Note("  short  "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void No_note_gives_nothing(string? note) => Assert.Equal("", PluginText.Note(note!));
}
