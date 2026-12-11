using System.IO.Compression;
using System.Text.Json;
using VarManager.Core.Builder;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.Core.Tests.Builder;

/// <summary>
/// D17-3 criterion 1, the diff test of docs/SPEC.md section 12: each package the user built with VaM's
/// Package Builder (kept outside git in <c>test vars\builder samples</c>, or the folder in
/// <c>VM_TEST_VARS</c>) is fed back through <see cref="BuildRewriter"/> and must come out with the same
/// references and dependency keys VaM wrote. Skipped when the samples aren't there. Output and failure
/// messages give sample numbers and counts only, never names from the samples.
/// </summary>
public sealed class BuilderSampleDiffTests(ITestOutputHelper output)
{
    [BuilderSamplesFact]
    public void Rebuilding_the_builder_samples_gives_VaMs_references_and_dependencies()
    {
        var samples = BuilderSamples.Files();
        Assert.NotEmpty(samples);
        var failures = new List<string>();
        for (var i = 0; i < samples.Count; i++)
        {
            using var stream = File.OpenRead(samples[i]);
            var result = SampleRebuild.Run(stream);
            output.WriteLine($"Sample {i + 1}: {result.Summary}");
            if (!result.Matches)
                failures.Add($"Sample {i + 1}: {result.Summary}");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void The_diff_harness_passes_a_package_VaM_would_have_written()
    {
        var result = SampleRebuild.Run(new MemoryStream(SyntheticSample().BuildBytes()));

        Assert.True(result.Matches, result.Summary);
        Assert.Equal(3, result.JsonFiles);
        Assert.Equal(7, result.References);
        Assert.Equal(2, result.Dependencies);
    }

    [Fact]
    public void The_diff_harness_catches_a_reference_VaM_wouldnt_have_written()
    {
        // The scene keeps an exact reference to a package without scripts: under Latest VaM writes .latest.
        var bytes = SyntheticSample()
            .AddFile("Saves/scene/Alice/Extra.json", VamJson.Lines(("id", "Bob.Hair.2:/Custom/Hair/Female/Bob/Short/Short.vam")))
            .BuildBytes();

        var result = SampleRebuild.Run(new MemoryStream(bytes));

        Assert.False(result.Matches);
        Assert.Equal(1, result.ValueMismatches);
    }

    /// <summary>A small package laid out as VaM's builder writes it: SELF:/ paths, .latest and an exact plugin reference.</summary>
    private static VarBuilder SyntheticSample() => new VarBuilder("Alice", "Sample", 1)
        .WithRawMeta("""
            {
               "licenseType" : "CC BY",
               "creatorName" : "Alice",
               "packageName" : "Sample",
               "standardReferenceVersionOption" : "Latest",
               "scriptReferenceVersionOption" : "Exact",
               "dependencies" : {
                  "Bob.Hair.latest" : {
                     "licenseType" : "CC BY",
                     "dependencies" : {
                     }
                  },
                  "Bob.Tools.13" : {
                     "licenseType" : "FC",
                     "dependencies" : {
                     }
                  }
               },
               "hadReferenceIssues" : "false",
               "referenceIssues" : [
               ]
            }
            """)
        .AddFile("Saves/scene/Alice/Beach.json", VamJson.Lines(
            ("id", "Bob.Hair.latest:/Custom/Hair/Female/Bob/Short/Short.vam"),
            ("plugin#0", "Bob.Tools.13:/Custom/Scripts/Bob/Tool.cslist"),
            ("faceDiffuseUrl", "SELF:/Custom/Atom/Person/Textures/Alice/face_D.png"),
            ("uid", "SELF:/Custom/Atom/Person/Morphs/female/Alice/Smile.vmi"),
            ("name", "Smile.vmi"),
            ("receiverTargetName", "ToggleOn")))
        .AddFile("Saves/scene/Alice/Beach.jpg", VarBuilder.TinyJpeg)
        .AddFile("Custom/Atom/Person/Textures/Alice/face_D.png", VarBuilder.TinyJpeg)
        .AddFile("Custom/Atom/Person/Morphs/female/Alice/Smile.vmi", "{}")
        .AddFile("Custom/Atom/Person/Morphs/female/Alice/Smile.vmb", [0])
        .AddFile("Custom/Atom/Person/Skin/Alice.vap", VamJson.Lines(
            ("torsoDiffuseUrl", "SELF:/Custom/Atom/Person/Textures/Alice/face_D.png")))
        .AddFile("Custom/Clothing/Female/Alice/Top/Top.vaj", VamJson.Lines(
            ("customTexture_MainTex", "./top_D.jpg")))
        .AddFile("Custom/Clothing/Female/Alice/Top/top_D.jpg", VarBuilder.TinyJpeg);
}

/// <summary>Where the builder samples are: VM_TEST_VARS, else &lt;repo&gt;\test vars; sub-folder "builder samples".</summary>
internal static class BuilderSamples
{
    public static string? Folder
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("VM_TEST_VARS") is { Length: > 0 } configured ? configured : RepoTestVars();
            if (root is null)
                return null;
            var folder = Path.Combine(root, "builder samples");
            return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.var").Any() ? folder : null;
        }
    }

    public static IReadOnlyList<string> Files() =>
        Folder is { } folder ? Directory.GetFiles(folder, "*.var").Order(StringComparer.OrdinalIgnoreCase).ToList() : [];

    private static string? RepoTestVars()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Path.Combine(dir.FullName, "test vars");
        }
        return null;
    }
}

/// <summary>A fact that needs the builder samples: skipped, not passed, when they aren't there.</summary>
internal sealed class BuilderSamplesFactAttribute : FactAttribute
{
    public BuilderSamplesFactAttribute()
    {
        if (BuilderSamples.Folder is null)
            Skip = "test vars/builder samples not found (set VM_TEST_VARS to the folder that holds it).";
    }
}

/// <summary>Lines of VaM-formatted JSON, one pair per line, as VaM's writer puts them.</summary>
internal static class VamJson
{
    public static string Lines(params (string Key, string Value)[] pairs) =>
        "{ \r\n" + string.Join(", \r\n", pairs.Select(p => $"   \"{p.Key}\" : \"{p.Value}\"")) + "\r\n}";
}

/// <summary>
/// Rebuilds a package VaM built (SPEC 12, "Diff test"): its entries are the included files and the only files
/// on "disk", its own meta.json gives the names, options and a stub catalogue, and its JSON goes through the
/// rewriter as it is (SELF:/ is stripped and added again). Compares parsed content, not bytes, order or line endings.
/// </summary>
internal sealed class SampleRebuild
{
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 512 };

    public int JsonFiles { get; private set; }

    /// <summary>String values that are references (a listed extension, ":/" or a presetName) in the sample's JSON.</summary>
    public int References { get; private set; }

    public int ValueMismatches { get; private set; }

    public int Dependencies { get; private set; }

    public int DependencyMismatches { get; private set; }

    public int IssueMismatches { get; private set; }

    public bool Matches => ValueMismatches == 0 && DependencyMismatches == 0 && IssueMismatches == 0;

    public string Summary =>
        $"{JsonFiles} JSON files, {References} references ({ValueMismatches} differ), {Dependencies} dependencies ({DependencyMismatches} differ), {IssueMismatches} issue differences";

    public static SampleRebuild Run(Stream var)
    {
        using var zip = new ZipArchive(var, ZipArchiveMode.Read);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        string? metaText = null;
        var files = new List<string>();
        foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            if (entry.FullName == "meta.json")
            {
                metaText = ReadText(entry);
                continue;
            }
            files.Add(entry.FullName);
            if (BuildRewriter.IsRewritten(entry.FullName) || entry.FullName.EndsWith(".vam", StringComparison.OrdinalIgnoreCase))
                texts[entry.FullName] = ReadText(entry);
        }
        using var meta = JsonDocument.Parse(metaText ?? "{}", Lenient);
        var root = meta.RootElement;
        var standard = ReferenceOptions.Normalize(Text(root, "standardReferenceVersionOption"), ReferenceOptions.Latest);
        var script = ReferenceOptions.Normalize(Text(root, "scriptReferenceVersionOption"), ReferenceOptions.Exact);

        var check = BuildRewriter.Check(new BuildInput
        {
            Creator = Text(root, "creatorName") ?? "",
            PackageName = Text(root, "packageName") ?? "",
            Files = files,
            // The sources as they were in Custom and Saves: local paths without SELF:/ (VaM strips it
            // anyway, so this only makes sure the rewriter puts every one back).
            ReadText = path => texts.GetValueOrDefault(path)?.Replace(BuildRewriter.Self, "", StringComparison.Ordinal),
            Disk = new MemoryVamFiles(files),
            Catalogue = Catalogue(root, standard),
            StandardOption = standard,
            ScriptOption = script,
        });

        var result = new SampleRebuild();
        foreach (var file in check.Files)
        {
            result.JsonFiles++;
            result.Compare(texts[file.Path], file.Text);
        }

        var expected = root.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object
            ? deps.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal)
            : [];
        var actual = check.Dependencies.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        result.Dependencies = expected.Count;
        result.DependencyMismatches = expected.Except(actual).Count() + actual.Except(expected).Count();

        var expectedIssues = root.TryGetProperty("referenceIssues", out var issues) && issues.ValueKind == JsonValueKind.Array
            ? issues.EnumerateArray().Select(i => Text(i, "issue") ?? "").ToList()
            : [];
        var actualIssues = check.Issues.Where(i => i.Kind != BuildIssueKinds.CaseMismatch).Select(i => i.Message).ToList();
        result.IssueMismatches = expectedIssues.Except(actualIssues).Count() + actualIssues.Except(expectedIssues).Count();
        return result;
    }

    /// <summary>
    /// SPEC 12's stub catalogue: each dependency key as an installed package; an exact key under the
    /// Latest option means the package has scripts; a missing dependency is left out.
    /// </summary>
    internal static BuildCatalogue Catalogue(JsonElement meta, string standard)
    {
        var catalogue = new BuildCatalogue();
        if (!meta.TryGetProperty("dependencies", out var deps) || deps.ValueKind != JsonValueKind.Object)
            return catalogue;
        foreach (var dep in deps.EnumerateObject())
        {
            if (dep.Value.ValueKind != JsonValueKind.Object || Text(dep.Value, "missing") == "true")
                continue;
            var dot = dep.Name.LastIndexOf('.');
            if (dot <= 0)
                continue;
            var id = dep.Name[..dot];
            var version = dep.Name[(dot + 1)..];
            var license = Text(dep.Value, "licenseType");
            if (int.TryParse(version, out var exact))
                catalogue.Add(id, exact, hasScripts: standard != ReferenceOptions.Exact, license);
            else if (version.StartsWith("min", StringComparison.Ordinal) && int.TryParse(version[3..], out var min))
                catalogue.Add(id, min, hasScripts: standard == ReferenceOptions.Latest, license);
            else if (catalogue.Versions(id).Count == 0)
                catalogue.Add(id, 1, hasScripts: false, license);
        }
        return catalogue;
    }

    private void Compare(string original, string rewritten)
    {
        JsonDocument? a = null, b = null;
        try
        {
            a = JsonDocument.Parse(original, Lenient);
            b = JsonDocument.Parse(rewritten, Lenient);
        }
        catch (JsonException)
        {
            // Not JSON a parser takes: compare the lines.
            var left = BuildText.Lines(original.TrimStart('﻿'));
            var right = BuildText.Lines(rewritten);
            References += left.Count(l => l.Contains(":/", StringComparison.Ordinal));
            ValueMismatches += left.Count == right.Count ? left.Zip(right).Count(p => p.First != p.Second) : Math.Max(1, Math.Abs(left.Count - right.Count));
            a?.Dispose();
            return;
        }
        using (a)
        using (b)
            Walk(a.RootElement, b.RootElement, null);
    }

    private void Walk(JsonElement a, JsonElement b, string? key)
    {
        if (a.ValueKind != b.ValueKind)
        {
            ValueMismatches++;
            return;
        }
        switch (a.ValueKind)
        {
            case JsonValueKind.Object:
                var right = b.EnumerateObject().ToList();
                var i = 0;
                foreach (var property in a.EnumerateObject())
                {
                    if (i >= right.Count || right[i].Name != property.Name)
                    {
                        ValueMismatches++;
                        return;
                    }
                    Walk(property.Value, right[i++].Value, property.Name);
                }
                break;
            case JsonValueKind.Array:
                var items = b.EnumerateArray().ToList();
                var j = 0;
                foreach (var item in a.EnumerateArray())
                {
                    if (j >= items.Count)
                    {
                        ValueMismatches++;
                        return;
                    }
                    Walk(item, items[j++], key);
                }
                break;
            case JsonValueKind.String:
                var value = a.GetString()!;
                if (BuildRewriter.HasReferenceExtension(value) || value.Contains(":/", StringComparison.Ordinal) || key == "presetName" && value.Contains(':'))
                    References++;
                if (value != b.GetString())
                    ValueMismatches++;
                break;
            default:
                if (a.GetRawText() != b.GetRawText())
                    ValueMismatches++;
                break;
        }
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return BuildText.Decode(memory.ToArray());
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
