using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

public class ReferenceScannerTests
{
    private static string[] Found(string text) => ReferenceScanner.Find(text).Select(r => r.ToString()).ToArray();

    [Fact]
    public void References_with_exact_latest_and_minN_versions_are_all_recognized()
    {
        const string scene = """
            {
              "atoms" : [ { "id" : "Person", "type" : "Person", "storables" : [
                { "id" : "hair", "url" : "Gale.Bob.3:/Custom/Hair/Female/Gale/Bob/Bob.vam" },
                { "id" : "skin", "url" : "Kestrel.Hana.latest:/Custom/Atom/Person/Textures/Hana/skin.jpg" },
                { "id" : "plugin#0", "pluginURL" : "AcidBubbles.Timeline.min280:/Custom/Scripts/AcidBubbles/Timeline/VamTimeline.AtomAnimation.cslist" }
              ] } ]
            }
            """;

        Assert.Equal(["Gale.Bob.3", "Kestrel.Hana.latest", "AcidBubbles.Timeline.min280"], Found(scene));
    }

    [Fact]
    public void Self_references_and_plain_paths_are_not_package_references() =>
        Assert.Empty(Found("""{ "a" : "SELF:/Custom/Hair/x.vam", "b" : "Custom/Hair/x.vam", "c" : "C:/VaM/Custom/x.vam", "d" : "http://example.com/x" }"""));

    [Fact]
    public void A_creator_name_with_a_space_is_kept_whole() =>
        Assert.Equal(["Anonymous Chunk.Maddie_Z_V1.1"], Found("""{ "url" : "Anonymous Chunk.Maddie_Z_V1.1:/Custom/Atom/Person/Morphs/female/x.vmi" }"""));

    [Fact]
    public void Each_reference_is_listed_once_and_versions_ignore_case()
    {
        var text = """{ "a" : "Gale.Bob.3:/a", "b" : "gale.bob.3:/b", "c" : "Gale.Bob.LATEST:/c" }""";

        Assert.Equal(["Gale.Bob.3", "Gale.Bob.latest"], Found(text));
    }

    [Fact]
    public void Script_lists_have_one_reference_per_line() =>
        Assert.Equal(["Moss.Tools.2", "Moss.Tools.min1"], Found("Moss.Tools.2:/Custom/Scripts/a.cs\r\nMoss.Tools.min1:/Custom/Scripts/b.cs\n"));

    [Fact]
    public void Broken_versions_are_skipped() =>
        Assert.Empty(Found("""{ "a" : "Gale.Bob.v3:/x", "b" : "Gale.Bob.min:/y", "c" : ":/z" }"""));
}
