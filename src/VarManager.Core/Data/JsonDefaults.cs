using System.Text.Json;
using System.Text.Json.Serialization;

namespace VarManager.Core.Data;

/// <summary>
/// The one set of System.Text.Json options for Var Manager's own data files: lenient on read
/// (comments, trailing commas, numbers written as strings, any property casing), camelCase on write.
/// </summary>
public static class JsonDefaults
{
    public static JsonSerializerOptions DataFile { get; } = Create(indented: true);

    /// <summary>Same rules, one object per line (actions.jsonl).</summary>
    public static JsonSerializerOptions JsonLines { get; } = Create(indented: false);

    private static JsonSerializerOptions Create(bool indented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            DefaultIgnoreCondition = indented ? JsonIgnoreCondition.Never : JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = indented,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
