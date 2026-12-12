using System.Text.Json;
using System.Text.Json.Serialization;

namespace VarManager.Core.Data;

/// <summary>
/// Reads a dictionary value by value: one that can't be read (null, or another type) is left out instead of
/// failing the whole file. Something that isn't an object reads as an empty dictionary.
/// </summary>
internal sealed class LenientDictionaryConverter<T> : JsonConverter<Dictionary<string, T>>
{
    public override Dictionary<string, T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var values = new Dictionary<string, T>();
        var element = JsonElement.ParseValue(ref reader);
        if (element.ValueKind != JsonValueKind.Object)
            return values;
        foreach (var member in element.EnumerateObject())
            if (LenientJson.TryRead<T>(member.Value, options, out var value))
                values[member.Name] = value;
        return values;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, T> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, options);
}

/// <summary>
/// Reads a list item by item: one that can't be read becomes null, for the owner to count and drop. Something that
/// isn't a list still fails, so the file's .bak is used.
/// </summary>
internal sealed class LenientListConverter<T> : JsonConverter<List<T>> where T : class
{
    public override List<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("A list was expected.");
        return [.. JsonElement.ParseValue(ref reader).EnumerateArray().Select(e => LenientJson.TryRead<T>(e, options, out var item) ? item : null!)];
    }

    public override void Write(Utf8JsonWriter writer, List<T> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, options);
}

internal static class LenientJson
{
    public static bool TryRead<T>(JsonElement element, JsonSerializerOptions options, out T value)
    {
        value = default!;
        try
        {
            if (element.ValueKind != JsonValueKind.Null && element.Deserialize<T>(options) is { } read)
            {
                value = read;
                return true;
            }
        }
        catch (JsonException)
        {
            // Left out.
        }
        return false;
    }
}
