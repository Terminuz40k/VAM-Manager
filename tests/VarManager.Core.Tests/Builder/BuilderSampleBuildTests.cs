using System.IO.Compression;
using System.Text.Json;
using VarManager.Core.Builder;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.Core.Tests.Builder;

/// <summary>
/// D17-4, the diff test used again (SPEC 12): each package the user built with VaM's Package Builder is unpacked
/// into a scratch VaM folder (its JSON without SELF:/, as the sources were), made into a project from its own
/// meta.json and contentList, and built with <see cref="PackageWriter"/>. The built package must hold the same
/// files, the same JSON values, the same dependency trees (top-level keys, and each key's licence and nested
/// dependencies), the same customOptions and the same meta.json fields. Skipped when the samples aren't there;
/// output gives sample numbers, the VaM version that built each, and counts only.
/// </summary>
public sealed class BuilderSampleBuildTests(ITestOutputHelper output)
{
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 512 };

    private static readonly string[] Fields =
        ["licenseType", "creatorName", "packageName", "standardReferenceVersionOption", "scriptReferenceVersionOption",
         "description", "credits", "instructions", "promotionalLink", "hadReferenceIssues"];

    [BuilderSamplesFact]
    public void Building_the_samples_again_gives_VaMs_packages()
    {
        var samples = BuilderSamples.Files();
        var failures = new List<string>();
        for (var i = 0; i < samples.Count; i++)
        {
            var summary = Rebuild(samples[i]);
            output.WriteLine($"Sample {i + 1} (programVersion {summary.ProgramVersion ?? "none"}): {summary.Text}");
            if (!summary.Matches)
                failures.Add($"Sample {i + 1}: {summary.Text}");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void The_build_harness_passes_a_package_built_the_same_way()
    {
        using var temp = new TempDirectory();
        var path = new VarBuilder("Alice", "Sample", 1)
            .WithRawMeta("""
                {
                   "licenseType" : "CC BY",
                   "creatorName" : "Alice",
                   "packageName" : "Sample",
                   "standardReferenceVersionOption" : "Latest",
                   "scriptReferenceVersionOption" : "Exact",
                   "description" : "",
                   "credits" : "",
                   "instructions" : "",
                   "promotionalLink" : "",
                   "contentList" : [ "Saves/scene/Alice", "Custom/Atom/Person/Textures/Alice/face_D.png" ],
                   "dependencies" : { "Bob.Hair.latest" : { "licenseType" : "CC BY", "dependencies" : { } } },
                   "hadReferenceIssues" : "false",
                   "referenceIssues" : [ ]
                }
                """)
            .AddFile("Saves/scene/Alice/Beach.json", VamJson.Lines(
                ("id", "Bob.Hair.latest:/Custom/Hair/Female/Bob/Short/Short.vam"),
                ("faceDiffuseUrl", "SELF:/Custom/Atom/Person/Textures/Alice/face_D.png")))
            .AddFile("Saves/scene/Alice/Beach.jpg", VarBuilder.TinyJpeg)
            .AddFile("Custom/Atom/Person/Textures/Alice/face_D.png", VarBuilder.TinyJpeg)
            .Build(temp.Path);

        var summary = Rebuild(path);

        Assert.True(summary.Matches, summary.Text);
        Assert.Equal(3, summary.Files);
        Assert.Equal(1, summary.JsonFiles);
    }

    private sealed record Summary(int Files, int JsonFiles, int FileMismatches, int ValueMismatches, int DependencyMismatches, int FieldMismatches, string? Error,
        int TreeMismatches = 0, bool OptionsMatch = true, string? ProgramVersion = null)
    {
        public bool Matches => Error is null && FileMismatches == 0 && ValueMismatches == 0 && DependencyMismatches == 0 && FieldMismatches == 0
            && TreeMismatches == 0 && OptionsMatch;

        public string Text => Error ?? $"{Files} files ({FileMismatches} differ), {JsonFiles} JSON files ({ValueMismatches} differ), {DependencyMismatches} dependency key differences, "
            + $"{TreeMismatches} nested dependency trees differ, customOptions {(OptionsMatch ? "same" : "differ")}, {FieldMismatches} meta.json field differences";
    }

    private static Summary Rebuild(string sample)
    {
        using var temp = new TempDirectory();
        var vam = temp.Combine("VaM");
        var expected = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string metaText;
        using (var zip = ZipFile.OpenRead(sample))
        {
            foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
                expected[entry.FullName] = Read(entry);
            metaText = BuildText.Decode(expected["meta.json"]);
            expected.Remove("meta.json");
        }
        // The sources as they were: VaM strips SELF:/ before it checks a value, so the rewrite has to put every one back.
        foreach (var (name, bytes) in expected)
        {
            var path = Path.Combine(vam, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, BuildRewriter.IsRewritten(name)
                ? BuildText.Encode(BuildText.Decode(bytes).Replace(BuildRewriter.Self, "", StringComparison.Ordinal))
                : bytes);
        }

        using var meta = JsonDocument.Parse(metaText, Lenient);
        var root = meta.RootElement;
        var project = new PackageProject
        {
            Id = "sample",
            Creator = Text(root, "creatorName") ?? "",
            PackageName = Text(root, "packageName") ?? "",
            License = Text(root, "licenseType") ?? "FC",
            Description = Text(root, "description") ?? "",
            Credits = Text(root, "credits") ?? "",
            Instructions = Text(root, "instructions") ?? "",
            PromotionalLink = Text(root, "promotionalLink") ?? "",
            StandardReferenceOption = ReferenceOptions.Normalize(Text(root, "standardReferenceVersionOption"), ReferenceOptions.Latest),
            ScriptReferenceOption = ReferenceOptions.Normalize(Text(root, "scriptReferenceVersionOption"), ReferenceOptions.Exact),
        };
        if (root.TryGetProperty("contentList", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray().Select(e => e.GetString()).OfType<string>().Select(ProjectFiles.Normalize))
            {
                if (Directory.Exists(ProjectFiles.ToFull(vam, item)))
                    ProjectFiles.Include(project, item, isFolder: true);
                else if (File.Exists(ProjectFiles.ToFull(vam, item)))
                    ProjectFiles.Include(project, item, isFolder: false);
            }
        }

        var outcome = PackageWriter.Build(new BuildRequest
        {
            Project = project,
            VamRoot = vam,
            Version = 1,
            OutputFolder = temp.Combine("out"),
            Catalogue = SampleRebuild.Catalogue(root, project.StandardReferenceOption),
            AllowProblems = true,
        });
        if (!outcome.Built)
            return new Summary(0, 0, 0, 0, 0, 0, $"not built: {(outcome.Error is null ? "problems" : "error")}", ProgramVersion: Text(root, "programVersion"));

        var built = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var zip = ZipFile.OpenRead(outcome.OutputPath!))
        {
            foreach (var entry in zip.Entries)
                built[entry.FullName] = Read(entry);
        }
        using var builtMeta = JsonDocument.Parse(built["meta.json"], Lenient);
        built.Remove("meta.json");

        var fileMismatches = expected.Keys.Except(built.Keys).Count() + built.Keys.Except(expected.Keys).Count();
        var jsonFiles = 0;
        var valueMismatches = 0;
        foreach (var name in expected.Keys.Intersect(built.Keys))
        {
            if (!BuildRewriter.IsRewritten(name))
            {
                if (!expected[name].AsSpan().SequenceEqual(built[name]))
                    valueMismatches++;
                continue;
            }
            jsonFiles++;
            if (!SameJson(expected[name], built[name]))
                valueMismatches++;
        }
        var expectedKeys = Keys(root);
        var builtKeys = Keys(builtMeta.RootElement);
        var dependencyMismatches = expectedKeys.Except(builtKeys).Count() + builtKeys.Except(expectedKeys).Count();
        var fieldMismatches = Fields.Count(f => (Text(root, f) ?? DefaultOf(f)) != (Text(builtMeta.RootElement, f) ?? DefaultOf(f)));
        // Each top-level dependency's value: its licence, the missing form, and its nested dependencies, recursively (property order aside).
        var treeMismatches = expectedKeys.Intersect(builtKeys).Count(k => !JsonElement.DeepEquals(Dependency(root, k), Dependency(builtMeta.RootElement, k)));
        var optionsMatch = SameOptions(root, builtMeta.RootElement);
        return new Summary(expected.Count, jsonFiles, fileMismatches, valueMismatches, dependencyMismatches, fieldMismatches, null,
            treeMismatches, optionsMatch, Text(root, "programVersion"));
    }

    private static JsonElement Dependency(JsonElement meta, string key) => meta.GetProperty("dependencies").GetProperty(key);

    /// <summary>customOptions as VaM wrote it; a package from a VaM that left it out counts as preloadMorphs "false", what the builder writes.</summary>
    private static bool SameOptions(JsonElement expected, JsonElement built)
    {
        if (!built.TryGetProperty("customOptions", out var b))
            return false;
        if (expected.TryGetProperty("customOptions", out var e))
            return JsonElement.DeepEquals(e, b);
        return Text(b, "preloadMorphs") == "false" && b.EnumerateObject().Count() == 1;
    }

    /// <summary>What VaM writes for a field an older VaM left out.</summary>
    private static string? DefaultOf(string field) => field switch
    {
        "standardReferenceVersionOption" => ReferenceOptions.Latest,
        "scriptReferenceVersionOption" => ReferenceOptions.Exact,
        "hadReferenceIssues" => "false",
        "licenseType" => null,
        _ => "",
    };

    private static bool SameJson(byte[] a, byte[] b)
    {
        string left = BuildText.Decode(a), right = BuildText.Decode(b);
        try
        {
            using var x = JsonDocument.Parse(left, Lenient);
            using var y = JsonDocument.Parse(right, Lenient);
            return JsonElement.DeepEquals(x.RootElement, y.RootElement);
        }
        catch (JsonException)
        {
            return BuildText.Lines(left).SequenceEqual(BuildText.Lines(right));
        }
    }

    private static HashSet<string> Keys(JsonElement meta) =>
        meta.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object
            ? deps.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
            : [];

    private static byte[] Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
