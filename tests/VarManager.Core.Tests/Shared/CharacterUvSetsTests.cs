using VarManager.Core.Shared;

namespace VarManager.Core.Tests.Shared;

/// <summary>T8-3: which UV set each character uses, and the UV set a generated look was made for.</summary>
public class CharacterUvSetsTests
{
    private static readonly List<CharacterUvSet> Known =
    [
        new() { Character = "Lexi", UvSet = "UV: Base Female", Gender = "female" },
        new() { Character = "Female 3", UvSet = "UV: Olympia", Gender = "female" },
        new() { Character = "Candace", UvSet = "UV: Base Female", Gender = "female" },
        new() { Character = "Male 1", UvSet = "UV: Base Male", Gender = "male" },
    ];

    [Theory]
    [InlineData("UV: Base Female", "Base Female")]
    [InlineData("  uv:Base Female ", "Base Female")]
    [InlineData("Base Female", "Base Female")]
    [InlineData(null, "")]
    public void The_UV_prefix_is_not_part_of_the_name(string? given, string expected) =>
        Assert.Equal(expected, CharacterUvSets.Normalize(given!));

    [Fact]
    public void Same_ignores_the_prefix_and_case_but_never_matches_empty()
    {
        Assert.True(CharacterUvSets.Same("UV: Base Female", "base female"));
        Assert.False(CharacterUvSets.Same("UV: Olympia", "Base Female"));
        Assert.False(CharacterUvSets.Same("", ""));
        Assert.False(CharacterUvSets.Same("UV:", null!));
    }

    [Fact]
    public void Pick_is_the_first_character_by_name_that_uses_the_UV_set()
    {
        Assert.Equal(["Candace", "Lexi"], CharacterUvSets.CharactersFor(Known, "Base Female"));
        Assert.Equal("Candace", CharacterUvSets.Pick(Known, "Base Female"));
        Assert.Equal("Candace", CharacterUvSets.Pick(Enumerable.Reverse(Known), "UV: Base Female")); // order given doesn't matter
        Assert.Equal("Female 3", CharacterUvSets.Pick(Known, "olympia"));
        Assert.Null(CharacterUvSets.Pick(Known, "Somebody Else"));
        Assert.Null(CharacterUvSets.Pick([], "Base Female"));
    }

    [Fact]
    public void Characters_can_be_narrowed_to_a_gender_and_unknown_genders_match_any()
    {
        var known = Known.Append(new CharacterUvSet { Character = "Futa", UvSet = "UV: Base Female", Gender = "male" })
            .Append(new CharacterUvSet { Character = "Unknown", UvSet = "UV: Base Female" }).ToList();

        Assert.Equal(["Candace", "Lexi", "Unknown"], CharacterUvSets.CharactersFor(known, "Base Female", "female"));
        Assert.Equal(["Futa", "Unknown"], CharacterUvSets.CharactersFor(known, "Base Female", "Male"));
        Assert.Equal(4, CharacterUvSets.CharactersFor(known, "Base Female", null).Count);
    }

    [Fact]
    public void The_bridge_file_round_trips_one_entry_per_character_sorted_by_name()
    {
        var text = CharacterUvSets.ToJson(Known.Append(new CharacterUvSet { Character = "lexi", UvSet = "UV: Base Female", Gender = "female" }), "2026-12-10T12:00:00+01:00");

        var read = CharacterUvSets.Parse(text, out var error);

        Assert.Null(error);
        Assert.Equal(["Candace", "Female 3", "lexi", "Male 1"], read.Select(c => c.Character));
        Assert.Equal("UV: Olympia", read[1].UvSet);
        Assert.Equal("male", read[3].Gender);
        Assert.Contains("\"writtenAt\" : \"2026-12-10T12:00:00+01:00\"", text);
        // The same characters give the same text whatever their order.
        Assert.Equal(CharacterUvSets.ToJson(Known, ""), CharacterUvSets.ToJson(Enumerable.Reverse(Known), ""));
    }

    [Fact]
    public void The_bridge_file_is_read_leniently()
    {
        var text = "\uFEFF{ // written by hand\n \"schemaVersion\" : \"1\", \"characters\" : [ { \"character\" : \" Lexi \", \"uvSet\" : \"UV: Base Female\" }, { \"uvSet\" : \"x\" }, \"junk\", ], }";

        var read = CharacterUvSets.Parse(text, out var error);

        Assert.Null(error);
        var lexi = Assert.Single(read);
        Assert.Equal("Lexi", lexi.Character);
        Assert.Equal("", lexi.Gender);
    }

    [Theory]
    [InlineData("{ \"schemaVersion\" : 2, \"characters\" : [ { \"character\" : \"Lexi\" } ] }", "newer")]
    [InlineData("not json", "isn't valid JSON")]
    [InlineData("[1]", "doesn't hold")]
    public void A_newer_or_broken_bridge_file_reads_as_empty_with_the_reason(string text, string reason)
    {
        var read = CharacterUvSets.Parse(text, out var error);

        Assert.Empty(read);
        Assert.Contains(reason, error);
    }

    [Theory]
    [InlineData("Custom/Atom/Person/Textures/VarManager/Tester/Swap/torsoDiffuse_abc123.png", "Custom/Atom/Person/Textures/VarManager/Tester/Swap")]
    [InlineData("./Custom/Atom/Person/Textures/VarManager/Tester/Swap/a.png", "Custom/Atom/Person/Textures/VarManager/Tester/Swap")]
    [InlineData("E:\\VaM\\Custom\\Atom\\Person\\Textures\\VarManager\\Tester\\Swap\\a.png", "Custom/Atom/Person/Textures/VarManager/Tester/Swap")]
    [InlineData("custom/atom/person/textures/varmanager/Tester/Swap/a.png", "custom/atom/person/textures/varmanager/Tester/Swap")]
    [InlineData("Kestrel.Hana.3:/Custom/Atom/Person/Textures/VarManager/Tester/Swap/a.png", null)] // a package
    [InlineData("SELF:/Custom/Atom/Person/Textures/VarManager/Tester/Swap/a.png", null)]
    [InlineData("Custom/Atom/Person/Textures/VarManager/Tester/a.png", null)] // no look folder
    [InlineData("Custom/Atom/Person/Textures/Kestrel/Hana/a.png", null)]
    [InlineData("", null)]
    [InlineData("Custom/Atom/Person/Textures/VarManager/Tester/../../../Other/a.png", null)] // ".." could lead anywhere
    [InlineData("Custom/Atom/Person/Textures/VarManager/../VarManager/Tester/Swap/a.png", null)]
    [InlineData("../Custom/Atom/Person/Textures/VarManager/Tester/Swap/a.png", null)]
    [InlineData("Custom\\Atom\\Person\\Textures\\VarManager\\Tester\\ .. \\Swap\\a.png", null)]
    public void A_generated_looks_folder_is_found_from_a_texture_path(string url, string? folder) =>
        Assert.Equal(folder, LookUvSet.GeneratedFolder(url));

    [Fact]
    public void The_UV_set_comes_from_the_job_that_made_the_texture()
    {
        const string job = """
            { "type" : "look", "inputs" : [ "Kestrel.Hana.3:/Saves/scene/Hana.json", "torsoDiffuse_abc123.png" ],
              "parameters" : { "creator" : "Tester", "look" : "Swap", "uvSet" : " Base Female " } }
            """;

        Assert.Equal("Base Female", LookUvSet.FromJob(job, "TORSODIFFUSE_abc123.png"));
        Assert.Null(LookUvSet.FromJob(job, "torsoDiffuse_ffffff.png")); // another run's file
        Assert.Equal("Base Female", LookUvSet.FromJob(job, null!));
        Assert.Null(LookUvSet.FromJob(job.Replace("\"uvSet\" : \" Base Female \"", "\"x\" : \"1\""), "torsoDiffuse_abc123.png")); // a look from before T8-3
        Assert.Null(LookUvSet.FromJob("not json", "a.png"));
    }

    [Fact]
    public void The_warning_names_both_UV_sets_and_the_characters_to_switch_to()
    {
        var warning = LookUvSet.Warning("Person", "Female 3", "UV: Olympia", "Base Female", "Tester/Swap", ["Candace", "Lexi"]);

        Assert.Contains("\"Base Female\"", warning);
        Assert.Contains("\"Olympia\"", warning);
        Assert.Contains("Female 3", warning);
        Assert.Contains("Candace, Lexi", warning);

        var none = LookUvSet.Warning("Person", "Female 3", "UV: Olympia", "Base Female", "Tester/Swap", []);
        Assert.Contains("No character known to use \"Base Female\"", none);
    }
}
