using System.IO.Compression;
using System.Text;
using System.Text.Json;
using VarManager.Core.Security;
using VarManager.Core.Shared;

namespace VarManager.Core.Packages;

public enum VarStatus
{
    Ok,
    /// <summary>The file can't be used: bad name, broken zip, or missing or broken meta.json. See the reason.</summary>
    Unreadable,
}

/// <summary>One file inside a .var.</summary>
public sealed record VarEntry(string Path, long Length);

/// <summary>The parts of meta.json the app uses.</summary>
public sealed record VarMeta
{
    public string? CreatorName { get; init; }

    public string? PackageName { get; init; }

    public string? Description { get; init; }

    public string? LicenseType { get; init; }

    public string? ProgramVersion { get; init; }

    /// <summary>References listed at the top level of "dependencies", in file order.</summary>
    public IReadOnlyList<string> DirectDependencies { get; init; } = [];

    /// <summary>Every reference at any depth (direct ones first), each once, case-insensitively.</summary>
    public IReadOnlyList<string> AllDependencies { get; init; } = [];

    public bool HadReferenceIssues { get; init; }

    /// <summary>
    /// "customOptions" › "preloadMorphs" (D18-2): true when the package asks VaM to load its morphs at
    /// every startup, false when it says not to, null when meta.json doesn't say. Not stored in the index.
    /// </summary>
    public bool? PreloadMorphs { get; init; }
}

public sealed record VarReadResult(
    string Path,
    PackageName? Name,
    VarStatus Status,
    string? Reason,
    VarMeta? Meta,
    IReadOnlyList<VarEntry> Entries,
    ContentSummary? Content = null,
    SecurityReport? Security = null)
{
    public bool IsReadable => Status == VarStatus.Ok;
}

/// <summary>
/// Opens a .var and reads meta.json leniently (BOM, comments, trailing commas, numbers and booleans
/// written as strings). A broken package never throws: it comes back <see cref="VarStatus.Unreadable"/>
/// with a reason, so a scan can log it and carry on.
/// </summary>
public static class VarReader
{
    public const string MetaEntryName = "meta.json";

    /// <summary>The meta.json custom option VaM's package builder writes for "Preload morphs" (D18-2).</summary>
    public const string PreloadMorphsOption = "preloadMorphs";

    /// <summary>Nesting deeper than this in "dependencies" is ignored (real files go 3–5 deep).</summary>
    public const int MaxDependencyDepth = 32;

    private static readonly JsonDocumentOptions Lenient = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 256,
    };

    public static VarReadResult Read(string path)
    {
        if (!PackageName.TryParseFileName(path, out var name, out var nameError))
            return Unreadable(path, null, $"File name: {nameError}", []);

        IReadOnlyList<VarEntry> entries = [];
        ContentSummary? content = null;
        SecurityReport? security = null;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            entries = zip.Entries
                .Where(e => !e.FullName.EndsWith('/'))
                .Select(e => new VarEntry(e.FullName.Replace('\\', '/'), e.Length))
                .ToList();
            content = ContentSummarizer.Summarize(zip);
            // U1-4: plugin code is checked while the zip is open; only code files are read further.
            security = SecurityScanner.Scan(zip);

            var metaEntry = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, MetaEntryName, StringComparison.OrdinalIgnoreCase));
            if (metaEntry is null)
                return Unreadable(path, name, "The package has no meta.json.", entries, content, security);

            string text;
            using (var reader = new StreamReader(metaEntry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                text = reader.ReadToEnd();

            return new VarReadResult(path, name, VarStatus.Ok, null, ParseMeta(text), entries, content, security);
        }
        catch (JsonException ex)
        {
            return Unreadable(path, name, $"meta.json isn't valid JSON: {ex.Message}", entries, content, security);
        }
        catch (InvalidDataException ex)
        {
            return Unreadable(path, name, $"The zip is damaged: {ex.Message}", entries, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return Unreadable(path, name, $"The file couldn't be read: {ex.Message}", entries, content);
        }
    }

    /// <summary>Parses meta.json text. Throws <see cref="JsonException"/> if it isn't JSON at all.</summary>
    public static VarMeta ParseMeta(string json)
    {
        using var doc = JsonDocument.Parse(json.TrimStart('﻿'), Lenient);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("meta.json doesn't contain a JSON object.");

        var direct = new List<string>();
        var all = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (TryGet(root, "dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
        {
            foreach (var dep in deps.EnumerateObject())
            {
                var reference = dep.Name.Trim();
                if (reference.Length == 0)
                    continue;
                if (!direct.Contains(reference, StringComparer.OrdinalIgnoreCase))
                    direct.Add(reference);
            }

            // Breadth-first so the direct references come first in AllDependencies.
            var queue = new Queue<(JsonElement Deps, int Depth)>();
            queue.Enqueue((deps, 1));
            while (queue.Count > 0)
            {
                var (level, depth) = queue.Dequeue();
                foreach (var dep in level.EnumerateObject())
                {
                    var reference = dep.Name.Trim();
                    if (reference.Length > 0 && seen.Add(reference))
                        all.Add(reference);
                    if (depth < MaxDependencyDepth
                        && dep.Value.ValueKind == JsonValueKind.Object
                        && TryGet(dep.Value, "dependencies", out var nested)
                        && nested.ValueKind == JsonValueKind.Object)
                    {
                        queue.Enqueue((nested, depth + 1));
                    }
                }
            }
        }

        return new VarMeta
        {
            CreatorName = Text(root, "creatorName"),
            PackageName = Text(root, "packageName"),
            Description = Text(root, "description"),
            LicenseType = Text(root, "licenseType"),
            ProgramVersion = Text(root, "programVersion"),
            DirectDependencies = direct,
            AllDependencies = all,
            HadReferenceIssues = Bool(root, "hadReferenceIssues"),
            PreloadMorphs = TryGet(root, "customOptions", out var options) && options.ValueKind == JsonValueKind.Object && TryGet(options, PreloadMorphsOption, out _)
                ? Bool(options, PreloadMorphsOption)
                : null,
        };
    }

    private static VarReadResult Unreadable(string path, PackageName? name, string reason, IReadOnlyList<VarEntry> entries, ContentSummary? content = null, SecurityReport? security = null) =>
        new(path, name, VarStatus.Unreadable, reason, null, entries, content, security);

    /// <summary>Property lookup that ignores case, as hand-edited meta.json files vary.</summary>
    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>Strings as they are; numbers and booleans as their JSON text (SimpleJSON mixes them).</summary>
    private static string? Text(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            _ => null,
        };
    }

    private static bool Bool(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v))
            return false;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => bool.TryParse(v.GetString(), out var b) && b,
            JsonValueKind.Number => v.TryGetInt32(out var n) && n != 0,
            _ => false,
        };
    }
}
