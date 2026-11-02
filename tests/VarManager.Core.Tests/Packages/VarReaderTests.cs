using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Packages;

public class VarReaderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Reads_name_entries_and_meta()
    {
        var path = new VarBuilder("Northlight", "Mira_Look", 4)
            .WithDescription("A look")
            .AddHair("Bob")
            .AddScene("Mira", persons: 1)
            .Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Ok, r.Status);
        Assert.Null(r.Reason);
        Assert.Equal("Northlight.Mira_Look.4", r.Name!.FullName);
        Assert.Equal("Northlight", r.Meta!.CreatorName);
        Assert.Equal("Mira_Look", r.Meta.PackageName);
        Assert.Equal("A look", r.Meta.Description);
        Assert.Equal("CC BY", r.Meta.LicenseType);
        Assert.Contains(r.Entries, e => e.Path == "meta.json");
        Assert.Contains(r.Entries, e => e.Path == "Saves/scene/Mira.json" && e.Length > 0);
        Assert.Contains(r.Entries, e => e.Path == "Custom/Hair/Female/Northlight/Bob/Bob.vab" && e.Length == 2048);
    }

    [Theory]
    [InlineData(MetaStyle.Valid)]
    [InlineData(MetaStyle.WithBom)]
    [InlineData(MetaStyle.TrailingCommas)]
    [InlineData(MetaStyle.WithComments)]
    public void Messy_but_valid_meta_json_is_read(MetaStyle style)
    {
        var path = new VarBuilder("A", "B", 1).WithMetaStyle(style).DependsOn("X.Y.1").Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Ok, r.Status);
        Assert.Equal("A", r.Meta!.CreatorName);
        Assert.Equal(["X.Y.1"], r.Meta.DirectDependencies);
    }

    [Fact]
    public void String_typed_numbers_and_booleans_are_read()
    {
        var path = new VarBuilder("A", "B", 1)
            .WithRawMeta("""{ "creatorName": "A", "packageName": "B", "programVersion": 1.22, "hadReferenceIssues": "true" }""")
            .Build(_temp.Path);

        var meta = VarReader.Read(path).Meta!;

        Assert.Equal("1.22", meta.ProgramVersion);
        Assert.True(meta.HadReferenceIssues);
    }

    [Fact]
    public void Property_names_match_case_insensitively()
    {
        var path = new VarBuilder("A", "B", 1)
            .WithRawMeta("""{ "CreatorName": "A", "Dependencies": { "X.Y.1": {} } }""")
            .Build(_temp.Path);

        var meta = VarReader.Read(path).Meta!;

        Assert.Equal("A", meta.CreatorName);
        Assert.Equal(["X.Y.1"], meta.DirectDependencies);
    }

    [Fact]
    public void UTF16_meta_json_with_a_BOM_is_read()
    {
        var json = """{ "creatorName": "Ünïcode", "dependencies": {} }""";
        var bytes = System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes(json)).ToArray();
        var path = new VarBuilder("A", "B", 1).WithMetaStyle(MetaStyle.Missing).AddFile("meta.json", bytes).Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Ok, r.Status);
        Assert.Equal("Ünïcode", r.Meta!.CreatorName);
    }

    // ---- unreadable ----

    [Fact]
    public void Broken_meta_json_is_unreadable_with_a_reason()
    {
        var path = new VarBuilder("A", "B", 1).WithMetaStyle(MetaStyle.Broken).AddTexture("t").Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Unreadable, r.Status);
        Assert.StartsWith("meta.json isn't valid JSON", r.Reason);
        Assert.Equal("A.B.1", r.Name!.FullName);
        Assert.NotEmpty(r.Entries);
    }

    [Fact]
    public void Meta_json_that_is_not_an_object_is_unreadable()
    {
        var path = new VarBuilder("A", "B", 1).WithRawMeta("[1, 2, 3]").Build(_temp.Path);

        Assert.Equal(VarStatus.Unreadable, VarReader.Read(path).Status);
    }

    [Fact]
    public void Missing_meta_json_is_unreadable()
    {
        var path = new VarBuilder("A", "B", 1).WithMetaStyle(MetaStyle.Missing).AddTexture("t").Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Unreadable, r.Status);
        Assert.Equal("The package has no meta.json.", r.Reason);
    }

    [Fact]
    public void Broken_zip_is_unreadable()
    {
        var path = new VarBuilder("A", "B", 1).AddTexture("t", 8192).AsBrokenZip().Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Unreadable, r.Status);
        Assert.StartsWith("The zip is damaged", r.Reason);
    }

    [Fact]
    public void Zero_byte_file_is_unreadable()
    {
        var path = Path.Combine(_temp.Path, "A.B.1.var");
        File.WriteAllBytes(path, []);

        Assert.Equal(VarStatus.Unreadable, VarReader.Read(path).Status);
    }

    [Fact]
    public void Bad_file_name_is_unreadable_without_opening_the_file()
    {
        var path = Path.Combine(_temp.Path, "Kestrel.Hana.3 (1).var");
        File.WriteAllBytes(path, new VarBuilder("Kestrel", "Hana", 3).BuildBytes());

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Unreadable, r.Status);
        Assert.StartsWith("File name:", r.Reason);
        Assert.Null(r.Name);
    }

    [Fact]
    public void A_missing_file_is_unreadable_not_thrown()
    {
        var r = VarReader.Read(Path.Combine(_temp.Path, "Gone.Pkg.1.var"));

        Assert.Equal(VarStatus.Unreadable, r.Status);
        Assert.StartsWith("The file couldn't be read", r.Reason);
    }

    [Fact]
    public void A_whole_library_reads_without_throwing_and_marks_exactly_the_broken_ones()
    {
        var info = FixtureLibrary.Generate(_temp.Combine("lib"), 500, seed: 3);

        var results = info.Files.Select(VarReader.Read).ToList();

        Assert.Equal(info.Unreadable, results.Count(r => r.Status == VarStatus.Unreadable));
        Assert.All(results.Where(r => r.Status == VarStatus.Unreadable), r => Assert.False(string.IsNullOrEmpty(r.Reason)));
    }

    // ---- dependencies ----

    [Fact]
    public void Direct_and_transitive_dependencies_are_both_available()
    {
        var path = new VarBuilder("Velvetbox", "Ines_Portrait", 6)
            .DependsOn("Kestrel.HairPack_02.7", "Kestrel.Base.3", "Moonward.SkinTextures.latest")
            .DependsOn("Moonward.SkinTextures.latest")
            .DependsOn("Saltmarsh.Morphs.min12")
            .Build(_temp.Path);

        var meta = VarReader.Read(path).Meta!;

        Assert.Equal(["Kestrel.HairPack_02.7", "Moonward.SkinTextures.latest", "Saltmarsh.Morphs.min12"], meta.DirectDependencies);
        Assert.Equal(
            ["Kestrel.HairPack_02.7", "Moonward.SkinTextures.latest", "Saltmarsh.Morphs.min12", "Kestrel.Base.3"],
            meta.AllDependencies);
    }

    [Fact]
    public void Deep_nesting_is_flattened()
    {
        var path = new VarBuilder("A", "B", 1).WithRawMeta("""
            { "dependencies": {
                "L1.P.1": { "dependencies": {
                    "L2.P.1": { "dependencies": {
                        "L3.P.1": { "dependencies": { "L4.P.1": {} } } } } } } } }
            """).Build(_temp.Path);

        var meta = VarReader.Read(path).Meta!;

        Assert.Equal(["L1.P.1"], meta.DirectDependencies);
        Assert.Equal(["L1.P.1", "L2.P.1", "L3.P.1", "L4.P.1"], meta.AllDependencies);
    }

    [Fact]
    public void Repeated_references_are_listed_once_whatever_their_case()
    {
        var path = new VarBuilder("A", "B", 1).WithRawMeta("""
            { "dependencies": {
                "X.Y.1": { "dependencies": { "x.y.1": {}, "Z.Q.latest": { "dependencies": { "X.Y.1": {} } } } },
                "z.q.LATEST": {} } }
            """).Build(_temp.Path);

        var meta = VarReader.Read(path).Meta!;

        Assert.Equal(["X.Y.1", "z.q.LATEST"], meta.DirectDependencies);
        Assert.Equal(["X.Y.1", "z.q.LATEST"], meta.AllDependencies);
    }

    [Fact]
    public void Odd_dependency_shapes_do_not_break_reading()
    {
        var path = new VarBuilder("A", "B", 1).WithRawMeta("""
            { "dependencies": {
                "Null.Value.1": null,
                "String.Value.1": "oops",
                "Array.Nested.1": { "dependencies": ["not", "an", "object"] },
                "": {},
                "Fine.One.1": { "dependencies": { "Fine.Two.2": {} } } } }
            """).Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Ok, r.Status);
        Assert.Equal(["Null.Value.1", "String.Value.1", "Array.Nested.1", "Fine.One.1"], r.Meta!.DirectDependencies);
        Assert.Contains("Fine.Two.2", r.Meta.AllDependencies);
    }

    [Fact]
    public void Dependencies_given_as_an_array_count_as_none()
    {
        var path = new VarBuilder("A", "B", 1).WithRawMeta("""{ "dependencies": ["X.Y.1"] }""").Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Ok, r.Status);
        Assert.Empty(r.Meta!.DirectDependencies);
    }

    [Fact]
    public void No_dependencies_gives_empty_lists()
    {
        var meta = VarReader.Read(new VarBuilder("A", "B", 1).Build(_temp.Path)).Meta!;

        Assert.Empty(meta.DirectDependencies);
        Assert.Empty(meta.AllDependencies);
    }
}
