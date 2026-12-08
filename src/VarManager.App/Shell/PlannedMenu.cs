using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VarManager.App.Shell;

/// <summary>One planned feature as the data file lists it (U1-3).</summary>
public sealed class PlannedMenuItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    /// <summary>The sidebar group key (<see cref="SidebarLayout"/>).</summary>
    [JsonPropertyName("group")]
    public string Group { get; set; } = "";

    /// <summary>"Phase 2", "Phase 3" or "Additions"; shown in the tooltip.</summary>
    [JsonPropertyName("phase")]
    public string Phase { get; set; } = "";

    [JsonPropertyName("backlog")]
    public string? Backlog { get; set; }

    /// <summary>Segoe Fluent Icons code point in hex, for example "E7B8".</summary>
    [JsonPropertyName("glyph")]
    public string? Glyph { get; set; }

    /// <summary>True once the feature has shipped: the real section shows in place of the greyed entry.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    /// <summary>Optional second tooltip line.</summary>
    [JsonPropertyName("note")]
    public string? Note { get; set; }

    /// <summary>The glyph as a character, or a generic one when the data file has none or a bad one.</summary>
    public string GlyphText =>
        int.TryParse(Glyph, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) && code is > 0 and <= 0xFFFF
            ? ((char)code).ToString()
            : "";
}

/// <summary>
/// The planned features shown greyed out in the sidebar (U1-3). The list lives in one data file,
/// Shell/PlannedMenu.json, embedded in the app; enabling a shipped feature is one line there.
/// </summary>
public static class PlannedMenu
{
    public const string ResourceName = "VarManager.App.Shell.PlannedMenu.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    private sealed class PlannedMenuFile
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("items")]
        public List<PlannedMenuItem>? Items { get; set; }
    }

    private static IReadOnlyList<PlannedMenuItem>? _items;

    /// <summary>The embedded list, read once. A broken file gives an empty list rather than a crash.</summary>
    public static IReadOnlyList<PlannedMenuItem> Items => _items ??= Load();

    public static IReadOnlyList<PlannedMenuItem> Load()
    {
        using var stream = typeof(PlannedMenu).Assembly.GetManifestResourceStream(ResourceName);
        return stream is null ? [] : Parse(stream);
    }

    public static IReadOnlyList<PlannedMenuItem> Parse(Stream stream)
    {
        try
        {
            var file = JsonSerializer.Deserialize<PlannedMenuFile>(stream, Options);
            return file?.Items?.Where(i => i is not null && !string.IsNullOrWhiteSpace(i.Id) && !string.IsNullOrWhiteSpace(i.Title)).ToList() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
