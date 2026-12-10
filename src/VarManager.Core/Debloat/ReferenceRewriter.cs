using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Packages;

namespace VarManager.Core.Debloat;

/// <summary>
/// Everything de-bloating a look changes inside it (D12-3), ready for <see cref="VarRepacker"/>:
/// the bundled files that go (null), the JSON entries with their SELF:/ references repointed, and
/// meta.json with the new dependencies and without the removed files in its content list.
/// </summary>
public sealed record DebloatEdit(
    IReadOnlyDictionary<string, byte[]?> Changes,
    IReadOnlyList<string> RemovedFiles,
    IReadOnlyList<string> AddedDependencies,
    int ReferencesRewritten,
    long BytesRemoved);

/// <summary>
/// Repoints a look's references to the files it bundles to the original packages (D12-3). Every
/// "SELF:/&lt;path&gt;" of a matched file, in every JSON entry of the look, becomes
/// "Creator.Package.Version:/&lt;path in that package&gt;". It is a global text replace, so storable IDs
/// ("SELF:/…/Dress.vam:Dress") and morph UIDs are covered as well as plain values. A match must end
/// where the path ends, so one path being a prefix of another never rewrites the longer one.
/// </summary>
public static class ReferenceRewriter
{
    public const string SelfPrefix = "SELF:/";

    /// <summary>Entries whose text can hold references: scenes, presets, item metadata, morph metadata, script lists.</summary>
    private static readonly string[] TextExtensions = [".json", ".vap", ".vaj", ".vam", ".vmi", ".cslist"];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Replaces each SELF:/ path in <paramref name="text"/> with its reference, longest paths first.
    /// <paramref name="references"/> maps entry paths ("Custom/Hair/…/Bob.vam") to references.
    /// </summary>
    public static string Rewrite(string text, IReadOnlyDictionary<string, string> references, out int count)
    {
        count = 0;
        foreach (var (path, reference) in references.OrderByDescending(r => r.Key.Length))
        {
            var needle = SelfPrefix + path;
            var builder = new StringBuilder(text.Length);
            var from = 0;
            var at = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            while (at >= 0)
            {
                var end = at + needle.Length;
                if (end < text.Length && IsPathChar(text[end]))
                {
                    at = text.IndexOf(needle, at + 1, StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                builder.Append(text, from, at - from).Append(reference);
                from = end;
                count++;
                at = text.IndexOf(needle, end, StringComparison.OrdinalIgnoreCase);
            }
            if (from > 0)
                text = builder.Append(text, from, text.Length - from).ToString();
        }
        return text;
    }

    /// <summary>A character that continues a file name: the match isn't the whole path.</summary>
    private static bool IsPathChar(char c) =>
        char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ' ' or '/' or '\\' or '(' or ')' or '[' or ']' or '+' or '&' or '\'' or '~' or '#';

    /// <summary>The repack that de-bloats a look: its matched items' files go, their SELF:/ paths are repointed.</summary>
    public static RepackSpec Spec(IEnumerable<ItemMatch> matches)
    {
        var matched = matches.Where(m => m.Status == MatchStatus.Matched && m.Target?.FullName is not null).ToList();
        var references = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in matched)
        {
            foreach (var file in match.Item.Files)
                references[file] = match.TargetReference(file)!;
        }
        return new RepackSpec
        {
            RemoveEntries = [.. references.Keys.Order(StringComparer.OrdinalIgnoreCase)],
            References = references,
            AddDependencies = [.. matched.Select(m => m.Target!).DistinctBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
                .Select(t => new RepackDependency(t.FullName!, t.LicenseType))],
        };
    }

    /// <summary>Works out the edit for the matched items of an open look. Reads the look; changes nothing.</summary>
    public static DebloatEdit Plan(ZipArchive look, IEnumerable<ItemMatch> matches)
    {
        var changes = Apply(look, Spec(matches));
        return new DebloatEdit(changes.Changes, changes.RemovedFiles, changes.AddedDependencies, changes.ReferencesRewritten, changes.BytesRemoved);
    }

    /// <summary>The new entry contents a spec gives an open package.</summary>
    public static RepackChanges Apply(ZipArchive zip, RepackSpec spec)
    {
        var removed = spec.RemoveEntries.Select(e => e.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        var removedFiles = new List<string>();
        var rewrittenEntries = new List<string>();
        var rewritten = 0;
        long bytes = 0;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (removed.Contains(name))
            {
                changes[entry.FullName] = null;
                removedFiles.Add(entry.FullName);
                bytes += entry.CompressedLength;
                continue;
            }
            if (spec.References.Count == 0
                || string.Equals(name, VarRepacker.MetaEntry, StringComparison.OrdinalIgnoreCase)
                || !TextExtensions.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
                continue;
            var (text, bom) = ReadText(entry);
            var updated = Rewrite(text, spec.References, out var count);
            if (count > 0)
            {
                changes[entry.FullName] = Encode(updated, bom);
                rewrittenEntries.Add(entry.FullName);
                rewritten += count;
            }
        }

        var stripped = new List<string>();
        var updateMeta = spec.AddDependencies.Count > 0 || removed.Count > 0 || spec.RemoveDependencies.Count > 0;
        if (zip.GetEntry(VarRepacker.MetaEntry) is { } meta && (updateMeta || spec.PreloadMorphs is not null))
        {
            var (text, bom) = ReadText(meta);
            if (updateMeta)
                text = UpdateMeta(text, spec.AddDependencies.Select(d => (d.FullName, d.License)), removed, spec.RemoveDependencies, stripped);
            if (spec.PreloadMorphs is not null)
                text = SetPreloadMorphs(text, spec.PreloadMorphs);
            changes[meta.FullName] = Encode(text, bom);
        }
        return new RepackChanges(changes, removedFiles, rewrittenEntries, [.. spec.AddDependencies.Select(d => d.FullName)], rewritten, bytes, stripped,
            spec.RemovedFileUses is null ? null : new Dictionary<string, List<string>>(spec.RemovedFileUses, StringComparer.OrdinalIgnoreCase),
            spec.PreloadMorphs);
    }

    /// <summary>
    /// Adds the dependencies (if missing), drops removed files from the content list, and strips the
    /// top-level dependencies named in <paramref name="strip"/> (with everything nested under them),
    /// adding the names actually stripped, as meta.json spells them, to <paramref name="stripped"/>.
    /// </summary>
    public static string UpdateMeta(
        string json,
        IEnumerable<(string FullName, string? License)> dependencies,
        IReadOnlySet<string> removed,
        IReadOnlyCollection<string>? strip = null,
        List<string>? stripped = null)
    {
        var node = JsonNode.Parse(json.TrimStart('﻿'), new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject()
            ?? throw new JsonException("meta.json doesn't contain a JSON object.");

        if (node["dependencies"] is not JsonObject deps)
            node["dependencies"] = deps = [];
        foreach (var (fullName, license) in dependencies)
        {
            if (deps.Any(d => string.Equals(d.Key, fullName, StringComparison.OrdinalIgnoreCase)))
                continue;
            deps[fullName] = new JsonObject { ["licenseType"] = license ?? "", ["dependencies"] = new JsonObject() };
        }
        if (strip is { Count: > 0 })
        {
            foreach (var key in deps.Select(d => d.Key).Where(k => strip.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                deps.Remove(key);
                stripped?.Add(key);
            }
        }
        if (node["contentList"] is JsonArray content)
        {
            for (var i = content.Count - 1; i >= 0; i--)
            {
                if (content[i] is JsonValue v && v.TryGetValue<string>(out var path) && removed.Contains(path.Replace('\\', '/')))
                    content.RemoveAt(i);
            }
        }
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>
    /// Sets "customOptions" › "preloadMorphs" to <paramref name="value"/> ("true" or "false", as VaM
    /// writes it) (D18-3). Every other field keeps its value and place; a missing customOptions is added
    /// at the end. Written the way the other repacks write meta.json.
    /// </summary>
    /// <exception cref="JsonException">meta.json isn't an object, or its customOptions isn't one.</exception>
    public static string SetPreloadMorphs(string json, string value)
    {
        var node = ParseMeta(json);
        if (node["customOptions"] is null)
            node["customOptions"] = new JsonObject { [VarReader.PreloadMorphsOption] = value };
        else if (node["customOptions"] is JsonObject options)
            options[VarReader.PreloadMorphsOption] = value;
        else
            throw new JsonException("meta.json's customOptions isn't an object.");
        return Serialize(node);
    }

    private static JsonObject ParseMeta(string json) =>
        JsonNode.Parse(json.TrimStart('\uFEFF'), new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })?.AsObject()
        ?? throw new JsonException("meta.json doesn't contain a JSON object.");

    private static string Serialize(JsonNode node) =>
        node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    internal static (string Text, bool Bom) ReadText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        return (Utf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom);
    }

    private static byte[] Encode(string text, bool bom) =>
        bom ? [0xEF, 0xBB, 0xBF, .. Utf8.GetBytes(text)] : Utf8.GetBytes(text);
}
