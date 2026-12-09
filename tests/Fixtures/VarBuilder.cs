using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VarManager.Fixtures;

/// <summary>How meta.json is written, to exercise the lenient reader.</summary>
public enum MetaStyle
{
    Valid,
    /// <summary>UTF-8 byte order mark before the JSON.</summary>
    WithBom,
    /// <summary>A trailing comma after the last property of every object.</summary>
    TrailingCommas,
    /// <summary>// and /* */ comments between properties.</summary>
    WithComments,
    /// <summary>Not JSON at all.</summary>
    Broken,
    /// <summary>No meta.json entry.</summary>
    Missing,
}

/// <summary>
/// Builds one synthetic .var (a zip) with VaM's layout: meta.json, scenes with Person atoms,
/// appearance presets, hair, clothing, morphs and textures, and SELF: or cross-package references.
/// Never real content: tests must not use real third-party packages (CLAUDE.md).
/// </summary>
public sealed class VarBuilder
{
    /// <summary>A valid 1×1 JPEG, so thumbnail code has something to decode.</summary>
    public static readonly byte[] TinyJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/" +
        "2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAABAAEDASIAAhEBAxEB/8QA" +
        "HwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkK" +
        "FhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXG" +
        "x8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAEC" +
        "AxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOE" +
        "hYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD3+iiigD//2Q==");

    private readonly List<(string Path, byte[] Data)> _entries = [];
    private readonly JsonObject _dependencies = [];
    private MetaStyle _metaStyle = MetaStyle.Valid;
    private bool _brokenZip;
    private string? _description;
    private string? _rawMeta;
    private string? _preloadMorphs;

    public VarBuilder(string creator, string package, int version)
    {
        Creator = creator;
        Package = package;
        Version = version;
    }

    public string Creator { get; }

    public string Package { get; }

    public int Version { get; }

    public string FileName => $"{Creator}.{Package}.{Version}.var";

    /// <summary>The reference other packages use: Creator.Package.Version.</summary>
    public string FullName => $"{Creator}.{Package}.{Version}";

    public VarBuilder WithMetaStyle(MetaStyle style)
    {
        _metaStyle = style;
        return this;
    }

    public VarBuilder WithDescription(string description)
    {
        _description = description;
        return this;
    }

    /// <summary>Sets "customOptions" › "preloadMorphs" in meta.json, as VaM's package builder writes it ("true" or "false").</summary>
    public VarBuilder WithPreloadMorphs(bool preload)
    {
        _preloadMorphs = preload ? "true" : "false";
        return this;
    }

    /// <summary>Writes this text as meta.json instead of the generated one (for odd real-world shapes).</summary>
    public VarBuilder WithRawMeta(string json)
    {
        _rawMeta = json;
        return this;
    }

    /// <summary>
    /// Adds a dependency reference (Creator.Package.12, .latest or .minN). Nested references are
    /// that package's own dependencies, as VaM writes them in meta.json.
    /// </summary>
    public VarBuilder DependsOn(string reference, params string[] nested)
    {
        var inner = new JsonObject();
        foreach (var n in nested)
            inner[n] = new JsonObject { ["licenseType"] = "CC BY", ["dependencies"] = new JsonObject() };
        _dependencies[reference] = new JsonObject { ["licenseType"] = "CC BY", ["dependencies"] = inner };
        return this;
    }

    /// <summary>Writes a zip that doesn't open: the central directory is cut off.</summary>
    public VarBuilder AsBrokenZip()
    {
        _brokenZip = true;
        return this;
    }

    public VarBuilder AddFile(string path, byte[] data)
    {
        _entries.Add((path.Replace('\\', '/'), data));
        return this;
    }

    public VarBuilder AddFile(string path, string text) => AddFile(path, Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// A scene under Saves/scene with <paramref name="persons"/> Person atoms plus a camera atom.
    /// Each Person references <paramref name="references"/> (SELF:/… or Creator.Package.N:/…).
    /// Adds the scene's .jpg thumbnail too.
    /// </summary>
    public VarBuilder AddScene(string name, int persons = 1, params string[] references) =>
        AddScene(name, persons, 0, references);

    /// <summary>
    /// A scene like a real one: <paramref name="persons"/> Person atoms, VaM's built-in atoms, three
    /// lights and <paramref name="props"/> props (CustomUnityAsset atoms).
    /// </summary>
    public VarBuilder AddStagedScene(string name, int persons, int props) => AddScene(name, persons, props, [], staged: true);

    private VarBuilder AddScene(string name, int persons, int props, string[] references, bool staged = false)
    {
        var atoms = new JsonArray();
        for (var i = 0; i < persons; i++)
            atoms.Add(PersonAtom(i == 0 ? "Person" : $"Person#{i + 1}", references));
        var others = new List<(string Id, string Type)> { ("WindowCamera", "WindowCamera") };
        if (staged)
        {
            others.AddRange([("CoreControl", "CoreControl"), ("PlayerNavigationPanel", "PlayerNavigationPanel"), ("VRController", "VRController")]);
            others.AddRange(Enumerable.Range(1, 3).Select(i => ($"InvisibleLight#{i}", "InvisibleLight")));
        }
        others.AddRange(Enumerable.Range(1, props).Select(i => ($"CustomUnityAsset#{i}", "CustomUnityAsset")));
        foreach (var (id, type) in others)
        {
            atoms.Add(new JsonObject
            {
                ["id"] = id,
                ["type"] = type,
                ["on"] = "true",
                ["storables"] = new JsonArray(),
            });
        }
        var scene = new JsonObject { ["version"] = "1.22.0.3", ["atoms"] = atoms };

        AddFile($"Saves/scene/{name}.json", scene.ToJsonString(Indented));
        return AddFile($"Saves/scene/{name}.jpg", TinyJpeg);
    }

    /// <summary>An appearance preset (.vap + .jpg) under Custom/Atom/Person/Appearance.</summary>
    public VarBuilder AddAppearancePreset(string name, params string[] references)
    {
        var preset = new JsonObject
        {
            ["setUnlistedParamsToDefault"] = "true",
            ["storables"] = Storables(references),
        };
        var folder = $"Custom/Atom/Person/Appearance/{Creator}/{name}";
        AddFile($"{folder}/Preset_{name}.vap", preset.ToJsonString(Indented));
        return AddFile($"{folder}/Preset_{name}.jpg", TinyJpeg);
    }

    /// <summary>A hair item: .vam, .vab, .vaj and a texture. Returns the SELF: path of its .vam.</summary>
    public VarBuilder AddHair(string name, out string selfPath) =>
        AddWearable("Hair", name, out selfPath);

    public VarBuilder AddHair(string name) => AddHair(name, out _);

    /// <summary>A clothing item: .vam, .vab, .vaj and a texture. Returns the SELF: path of its .vam.</summary>
    public VarBuilder AddClothing(string name, out string selfPath) =>
        AddWearable("Clothing", name, out selfPath);

    public VarBuilder AddClothing(string name) => AddClothing(name, out _);

    /// <summary>A morph: .vmi + .vmb. Returns the SELF: path of its .vmi.</summary>
    public VarBuilder AddMorph(string name, out string selfPath)
    {
        var folder = $"Custom/Atom/Person/Morphs/female/{Creator}";
        AddFile($"{folder}/{name}.vmi", new JsonObject { ["id"] = name, ["displayName"] = name, ["group"] = "Morph" }.ToJsonString());
        AddFile($"{folder}/{name}.vmb", Bytes(name, 512));
        selfPath = $"SELF:/{folder}/{name}.vmi";
        return this;
    }

    public VarBuilder AddMorph(string name) => AddMorph(name, out _);

    /// <summary>A skin texture under Custom/Atom/Person/Textures.</summary>
    public VarBuilder AddTexture(string name, int bytes = 1024) =>
        AddFile($"Custom/Atom/Person/Textures/{Creator}/{name}.jpg", Bytes(name, bytes));

    /// <summary>
    /// A skin texture image of the given size under Custom/Atom/Person/Textures/&lt;Creator&gt;/&lt;folder&gt;/
    /// (T8-1): a real, decodable grey PNG for a ".png" name, otherwise a JPEG header that only states
    /// the size. Returns the SELF:/ path.
    /// </summary>
    public VarBuilder AddTextureImage(string folder, string fileName, int width, int height, out string selfPath)
    {
        var path = $"Custom/Atom/Person/Textures/{Creator}/{folder}/{fileName}";
        selfPath = "SELF:/" + path;
        return AddFile(path, fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? Images.Png(width, height) : Images.JpegHeader(width, height));
    }

    public VarBuilder AddTextureImage(string folder, string fileName, int width, int height) => AddTextureImage(folder, fileName, width, height, out _);

    /// <summary>
    /// A preset whose <c>textures</c> storable fills the given slots ("faceDiffuseUrl" to a path), under
    /// Custom/Atom/Person/&lt;kind&gt;/&lt;Creator&gt;/ (T8-1). Kind is "Appearance" or "Skin". With
    /// <paramref name="character"/>, a geometry storable names it. Adds the preset's .jpg thumbnail too.
    /// </summary>
    public VarBuilder AddTexturedPreset(string name, IReadOnlyDictionary<string, string> slots, string kind = "Appearance", string? character = null, bool thumbnail = true)
    {
        var storables = new JsonArray();
        if (character is not null)
            storables.Add(new JsonObject { ["id"] = "geometry", ["character"] = character });
        storables.Add(new JsonObject { ["id"] = "skin", ["Gloss"] = "6" });
        storables.Add(TexturesStorable(slots));
        var preset = new JsonObject { ["setUnlistedParamsToDefault"] = "true", ["storables"] = storables };
        var folder = $"Custom/Atom/Person/{kind}/{Creator}";
        AddFile($"{folder}/Preset_{name}.vap", preset.ToJsonString(Indented));
        return thumbnail ? AddFile($"{folder}/Preset_{name}.jpg", TinyJpeg) : this;
    }

    /// <summary>
    /// A scene with one Person atom per entry of <paramref name="persons"/> (atom id to its slots and
    /// character), plus a camera atom whose storables also hold a <c>textures</c> id, which must be ignored (T8-1).
    /// </summary>
    public VarBuilder AddTexturedScene(string name, params (string Atom, string? Character, IReadOnlyDictionary<string, string> Slots)[] persons)
    {
        var atoms = new JsonArray();
        foreach (var (atom, character, slots) in persons)
        {
            var storables = new JsonArray
            {
                TexturesStorable(slots),
                new JsonObject { ["id"] = "geometry", ["character"] = character ?? "Female 1", ["morphs"] = new JsonArray() },
            };
            // "type" after "storables", as some writers order it.
            atoms.Add(new JsonObject { ["id"] = atom, ["on"] = "true", ["storables"] = storables, ["type"] = "Person" });
        }
        atoms.Add(new JsonObject
        {
            ["id"] = "WindowCamera",
            ["type"] = "WindowCamera",
            ["storables"] = new JsonArray { TexturesStorable(new Dictionary<string, string> { ["faceDiffuseUrl"] = "SELF:/not/a/skin.jpg" }) },
        });
        var scene = new JsonObject { ["version"] = "1.22.0.3", ["atoms"] = atoms };
        AddFile($"Saves/scene/{name}.json", scene.ToJsonString(Indented));
        return AddFile($"Saves/scene/{name}.jpg", TinyJpeg);
    }

    /// <summary>VaM's textures storable: every slot key, empty unless given.</summary>
    private static JsonObject TexturesStorable(IReadOnlyDictionary<string, string> slots)
    {
        var textures = new JsonObject { ["id"] = "textures" };
        foreach (var zone in new[] { "face", "torso", "limbs", "genitals" })
        {
            foreach (var map in new[] { "Diffuse", "Specular", "Gloss", "Normal", "Decal", "Detail" })
            {
                var key = zone + map + "Url";
                textures[key] = slots.TryGetValue(key, out var value) ? value : "";
            }
        }
        textures["autoBlendGenitalTextures"] = "true";
        return textures;
    }

    /// <summary>Plugin source under Custom/Scripts/&lt;Creator&gt;/ (U1-4); made-up code, never a real plugin.</summary>
    public VarBuilder AddPlugin(string name, string source) =>
        AddFile($"Custom/Scripts/{Creator}/{name}.cs", source);

    /// <summary>A harmless synthetic plugin: a VaM script that only logs its name.</summary>
    public const string HarmlessPlugin =
        "using UnityEngine;\nnamespace Synthetic\n{\n    public class Hello : MVRScript\n    {\n        public override void Init()\n        {\n            SuperController.LogMessage(\"Hello\");\n        }\n    }\n}\n";

    /// <summary>Writes the .var into <paramref name="folder"/> and returns its path.</summary>
    public string Build(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024))
            WriteTo(file);
        return path;
    }

    public byte[] BuildBytes()
    {
        using var memory = new MemoryStream();
        WriteTo(memory);
        return memory.ToArray();
    }

    public string MetaJson() => _rawMeta ?? FormatMeta(MetaObject(), _metaStyle);

    private void WriteTo(Stream output)
    {
        if (_brokenZip)
        {
            // A zip header with no central directory: opening it fails.
            var real = new VarBuilder(Creator, Package, Version).BuildBytes();
            output.Write(real, 0, real.Length / 2);
            return;
        }

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        if (_metaStyle != MetaStyle.Missing)
            Write(zip, "meta.json", MetaBytes());
        foreach (var (entryPath, data) in _entries)
            Write(zip, entryPath, data);
    }

    private static void Write(ZipArchive zip, string path, byte[] data)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Fastest);
        entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(data);
    }

    private byte[] MetaBytes()
    {
        var text = MetaJson();
        var bytes = Encoding.UTF8.GetBytes(text);
        return _metaStyle == MetaStyle.WithBom ? [0xEF, 0xBB, 0xBF, .. bytes] : bytes;
    }

    private JsonObject MetaObject() => new()
    {
        ["licenseType"] = "CC BY",
        ["creatorName"] = Creator,
        ["packageName"] = Package,
        ["standardReferenceVersionOption"] = "Latest",
        ["scriptReferenceVersionOption"] = "Exact",
        ["description"] = _description ?? $"Synthetic test package {FullName}",
        ["credits"] = "",
        ["instructions"] = "",
        ["promotionalLink"] = "",
        ["programVersion"] = "1.22.0.3",
        ["contentList"] = new JsonArray(_entries.Select(e => (JsonNode?)JsonValue.Create(e.Path)).ToArray()),
        ["dependencies"] = _dependencies.DeepClone(),
        ["customOptions"] = _preloadMorphs is null
            ? new JsonObject { ["disableMorphPreload"] = "true" }
            : new JsonObject { ["disableMorphPreload"] = "true", ["preloadMorphs"] = _preloadMorphs },
        ["hadReferenceIssues"] = "false",
        ["referenceIssues"] = new JsonArray(),
    };

    private static string FormatMeta(JsonObject meta, MetaStyle style) => style switch
    {
        MetaStyle.Broken => "{ \"creatorName\": \"broken\", \"dependencies\": { \"unterminated",
        MetaStyle.TrailingCommas => meta.ToJsonString(Indented).Replace("\n}", ",\n}").Replace("\n  }", ",\n  }"),
        MetaStyle.WithComments => "// written by a hand-edited packer\n" +
            meta.ToJsonString(Indented).Replace("\"licenseType\"", "/* license */ \"licenseType\""),
        _ => meta.ToJsonString(Indented),
    };

    private VarBuilder AddWearable(string kind, string name, out string selfPath)
    {
        var folder = $"Custom/{kind}/Female/{Creator}/{name}";
        AddFile($"{folder}/{name}.vam", new JsonObject
        {
            ["itemType"] = kind + "Female",
            ["uid"] = $"{Creator}:{name}",
            ["displayName"] = name,
            ["creatorName"] = Creator,
            ["tags"] = kind == "Hair" ? "Head,Long" : "Torso",
        }.ToJsonString());
        AddFile($"{folder}/{name}.vab", Bytes(name + ".vab", 2048));
        AddFile($"{folder}/{name}.vaj", new JsonObject { ["storables"] = new JsonArray() }.ToJsonString());
        AddFile($"{folder}/{name}_D.jpg", Bytes(name + "_D", 1024));
        selfPath = $"SELF:/{folder}/{name}.vam";
        return this;
    }

    private static JsonObject PersonAtom(string id, string[] references) => new()
    {
        ["id"] = id,
        ["on"] = "true",
        ["type"] = "Person",
        ["position"] = new JsonObject { ["x"] = "0", ["y"] = "0", ["z"] = "0" },
        ["storables"] = Storables(references),
    };

    /// <summary>VaM-style storables. SimpleJSON writes most values as strings ("0.65").</summary>
    private static JsonArray Storables(string[] references)
    {
        var clothing = new JsonArray();
        var hair = new JsonArray();
        var morphs = new JsonArray();
        foreach (var r in references)
        {
            if (r.Contains("/Clothing/", StringComparison.Ordinal))
                clothing.Add(new JsonObject { ["id"] = r, ["internalId"] = r, ["enabled"] = "true" });
            else if (r.Contains("/Hair/", StringComparison.Ordinal))
                hair.Add(new JsonObject { ["id"] = r, ["internalId"] = r, ["enabled"] = "true" });
            else
                morphs.Add(new JsonObject { ["uid"] = r, ["name"] = Path.GetFileNameWithoutExtension(r), ["value"] = "0.65" });
        }

        return
        [
            new JsonObject
            {
                ["id"] = "geometry",
                ["character"] = "Female",
                ["clothing"] = clothing,
                ["hair"] = hair,
                ["morphs"] = morphs,
            },
            new JsonObject { ["id"] = "skin", ["Specular Intensity"] = "0.8" },
            new JsonObject { ["id"] = "BreastControl", ["mass"] = "0.62", ["spring"] = "48" },
            new JsonObject { ["id"] = "GluteControl", ["spring"] = "35" },
        ];
    }

    private static byte[] Bytes(string seed, int length)
    {
        var data = new byte[length];
        new Random(StringComparer.Ordinal.GetHashCode(seed) & 0x7FFFFFFF ^ seed.Length).NextBytes(data);
        var stamp = Encoding.UTF8.GetBytes(seed);
        Array.Copy(stamp, data, Math.Min(stamp.Length, length));
        return data;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
}
