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

    /// <summary>Works out the edit for the matched items of an open look. Reads the look; changes nothing.</summary>
    public static DebloatEdit Plan(ZipArchive look, IEnumerable<ItemMatch> matches)
    {
        var matched = matches.Where(m => m.Status == MatchStatus.Matched && m.Target?.FullName is not null).ToList();
        var references = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var match in matched)
        {
            foreach (var file in match.Item.Files)
                references[file] = match.TargetReference(file)!;
        }
        var removed = references.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in removed)
            changes[file] = null;

        var rewritten = 0;
        long bytes = 0;
        foreach (var entry in look.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (removed.Contains(name))
            {
                bytes += entry.Length;
                continue;
            }
            if (string.Equals(name, VarRepacker.MetaEntry, StringComparison.OrdinalIgnoreCase)
                || !TextExtensions.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
                continue;
            var (text, bom) = ReadText(entry);
            var updated = Rewrite(text, references, out var count);
            if (count > 0)
            {
                changes[entry.FullName] = Encode(updated, bom);
                rewritten += count;
            }
        }

        var dependencies = matched.Select(m => m.Target!).DistinctBy(t => t.FullName, StringComparer.OrdinalIgnoreCase).ToList();
        if (look.GetEntry(VarRepacker.MetaEntry) is { } meta && (dependencies.Count > 0 || removed.Count > 0))
        {
            var (text, bom) = ReadText(meta);
            changes[meta.FullName] = Encode(UpdateMeta(text, dependencies.Select(d => (d.FullName!, d.LicenseType)), removed), bom);
        }
        return new DebloatEdit(changes, [.. removed.Order(StringComparer.OrdinalIgnoreCase)], [.. dependencies.Select(d => d.FullName!)], rewritten, bytes);
    }

    /// <summary>Adds the dependencies (if missing) and drops removed files from the content list.</summary>
    public static string UpdateMeta(string json, IEnumerable<(string FullName, string? License)> dependencies, IReadOnlySet<string> removed)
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

    private static (string Text, bool Bom) ReadText(ZipArchiveEntry entry)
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
