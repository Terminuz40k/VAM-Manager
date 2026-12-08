using System.IO.Compression;
using System.Text.Json;

namespace VarManager.Textures.Daz;

/// <summary>
/// One image a material preset puts on a surface channel. <see cref="Channels"/> holds every name the
/// channel goes by in the file (property key, id, label, name), because 3Delight, Iray Uber and PBR Skin
/// presets name the same channel differently. <see cref="ImagePath"/> is the path as the preset writes
/// it, URL-decoded: usually relative to a DAZ content library (<c>/Runtime/Textures/...</c>).
/// </summary>
/// <param name="UvSet">The UV set the preset's material entry names (<c>uv_set</c>, URL-decoded), or null.</param>
public sealed record DufSurfaceImage(string Surface, IReadOnlyList<string> Channels, string ImagePath, bool Layered, string? UvSet = null);

/// <summary>
/// A DAZ material preset (<c>.duf</c>, T11-5): which image each surface channel uses (SPEC 15.6).
/// Only reads; never writes into the DAZ library (texture hard rule 1).
/// </summary>
/// <remarks>
/// A .duf is DSON JSON, often gzip-compressed. Surfaces are in <c>scene.materials</c>: each lists its
/// material <c>groups</c> (the surface names) and may point at a <c>material_library</c> entry by
/// <c>url: "#id"</c>; channels are material properties (<c>"diffuse": { "channel": {...} }</c>) or entries
/// of an <c>extra[].channels</c> list (Iray shaders). A channel's image is <c>image_file</c> (a path) or
/// <c>image</c> (a path or a <c>#id</c> into <c>image_library</c>, whose first map layer is the file).
/// </remarks>
public sealed class DufMaterialPreset
{
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private DufMaterialPreset(IReadOnlyList<DufSurfaceImage> images) => Images = images;

    /// <summary>Every surface channel that has an image, in file order.</summary>
    public IReadOnlyList<DufSurfaceImage> Images { get; }

    /// <summary>Reads a preset file, gzip-compressed or plain.</summary>
    public static DufMaterialPreset Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    /// <summary>Reads a preset from a stream, gzip-compressed or plain.</summary>
    public static DufMaterialPreset Read(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        Stream source = new MemoryStream(bytes);
        if (bytes.Length >= 2 && bytes[0] == 0x1f && bytes[1] == 0x8b)
            source = new GZipStream(source, CompressionMode.Decompress);
        using (source)
        using (var reader = new StreamReader(source, detectEncodingFromByteOrderMarks: true))
            return Parse(reader.ReadToEnd());
    }

    /// <summary>Reads a preset's JSON text.</summary>
    public static DufMaterialPreset Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, Lenient);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException("The material preset is not valid DSON JSON: " + e.Message, e);
        }

        using (doc)
        {
            try
            {
                return ParseDocument(doc);
            }
            catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException)
            {
                // A wrong value kind somewhere (a null material, a number as a group name): the file is damaged, not the app.
                throw new InvalidDataException("The material preset has an unexpected structure: " + e.Message, e);
            }
        }
    }

    private static DufMaterialPreset ParseDocument(JsonDocument doc)
    {
        {
            var root = doc.RootElement;
            var imageLibrary = new Dictionary<string, (string Path, bool Layered)>(StringComparer.Ordinal);
            foreach (var image in Array(root, "image_library"))
            {
                var maps = Array(image, "map").Select(m => Text(m, "url")).Where(u => !string.IsNullOrEmpty(u)).ToList();
                if (Text(image, "id") is { } id && maps.Count > 0)
                    imageLibrary[Uri.UnescapeDataString(id)] = (maps[0]!, maps.Count > 1);
            }

            var materialLibrary = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var material in Array(root, "material_library"))
                if (Text(material, "id") is { } id)
                    materialLibrary[Uri.UnescapeDataString(id)] = material;

            var images = new List<DufSurfaceImage>();
            var scene = root.TryGetProperty("scene", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
            foreach (var material in scene.ValueKind == JsonValueKind.Object ? Array(scene, "materials") : [])
            {
                if (material.ValueKind != JsonValueKind.Object)
                    continue;
                var url = Text(material, "url") ?? "";
                var uvSet = Text(material, "uv_set") is { Length: > 0 } uvUrl ? UvSetName(uvUrl) : null;
                var fragment = url.StartsWith('#') ? Uri.UnescapeDataString(url[1..]) : null;
                var surfaces = Array(material, "groups").Where(g => g.ValueKind == JsonValueKind.String).Select(g => g.GetString()).OfType<string>().ToList();
                if (surfaces.Count == 0 && (Text(material, "id") ?? fragment) is { } name)
                    surfaces.Add(Uri.UnescapeDataString(name));

                // The scene entry's own channels win over the library entry it points at.
                var channels = new Dictionary<string, ChannelImage>(StringComparer.OrdinalIgnoreCase);
                if (fragment is not null && materialLibrary.TryGetValue(fragment, out var definition))
                    CollectChannels(definition, imageLibrary, channels);
                CollectChannels(material, imageLibrary, channels);

                foreach (var surface in surfaces)
                    foreach (var channel in channels.Values)
                        if (!string.IsNullOrEmpty(channel.Image))
                            images.Add(new DufSurfaceImage(surface, channel.Names, channel.Image, channel.Layered, uvSet));
            }
            return new DufMaterialPreset(images);
        }
    }

    /// <summary>
    /// Channels of one material object, keyed by channel id. An explicit null image is kept, so a scene
    /// entry that clears a library entry's map really clears it.
    /// </summary>
    private static void CollectChannels(JsonElement material, Dictionary<string, (string Path, bool Layered)> imageLibrary,
        Dictionary<string, ChannelImage> channels)
    {
        foreach (var property in material.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("channel", out _))
                AddChannel(property.Name, property.Value, imageLibrary, channels);
        }
        foreach (var extra in Array(material, "extra"))
            foreach (var entry in Array(extra, "channels"))
                if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("channel", out _))
                    AddChannel(null, entry, imageLibrary, channels);
    }

    private static void AddChannel(string? key, JsonElement entry, Dictionary<string, (string Path, bool Layered)> imageLibrary,
        Dictionary<string, ChannelImage> channels)
    {
        var channel = entry.GetProperty("channel");
        if (channel.ValueKind != JsonValueKind.Object)
            return;
        var names = new[] { key, Text(channel, "id"), Text(channel, "label"), Text(channel, "name") }
            .OfType<string>().Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0)
            return;

        // Only a channel that says something about its image changes it; value-only entries keep the library's image.
        if (!TryImage(channel, imageLibrary, out var image, out var layered) && !TryImage(entry, imageLibrary, out image, out layered))
        {
            if (!channels.ContainsKey(names[0]))
                channels[names[0]] = new ChannelImage(names, null, false);
            return;
        }
        channels[names[0]] = new ChannelImage(names, image, layered);
    }

    /// <summary>
    /// The image of a channel object: <c>image_file</c>, or <c>image</c> resolved through the image
    /// library. A layered image reports its first (base) layer. False when the object names no image;
    /// true with a null image when it clears the map.
    /// </summary>
    private static bool TryImage(JsonElement e, Dictionary<string, (string Path, bool Layered)> imageLibrary, out string? image, out bool layered)
    {
        image = null;
        layered = false;
        foreach (var name in new[] { "image_file", "image" })
        {
            if (!e.TryGetProperty(name, out var value))
                continue;
            if (value.ValueKind == JsonValueKind.Null)
                return true;
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text)
                continue;
            var id = Uri.UnescapeDataString(text.StartsWith('#') ? text[1..] : text);
            if (imageLibrary.TryGetValue(id, out var entry))
            {
                image = Uri.UnescapeDataString(entry.Path);
                layered = entry.Layered;
            }
            else
                image = text.StartsWith('#') ? null : Uri.UnescapeDataString(text);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Finds the file a preset image path names: under one of the DAZ library roots, then by file name
    /// among <paramref name="candidates"/> (the skin's own folder, for a skin copied out of a library),
    /// then as an absolute path. Null when none exists.
    /// </summary>
    public static string? Resolve(string imagePath, IEnumerable<string> libraryRoots, IEnumerable<string> candidates)
    {
        var relative = imagePath.Replace('\\', '/').TrimStart('/');
        foreach (var root in libraryRoots)
        {
            var full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full))
                return Path.GetFullPath(full);
        }
        var name = Path.GetFileName(relative);
        var byName = candidates.Where(c => string.Equals(Path.GetFileName(c), name, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (byName is not null)
            return byName;
        return Path.IsPathFullyQualified(imagePath) && File.Exists(imagePath) ? imagePath : null;
    }

    /// <summary><c>/data/.../UV%20Sets/DAZ%203D/Base/Base%20Female.dsf#Base%20Female</c> → <c>Base Female</c>.</summary>
    private static string UvSetName(string url)
    {
        var decoded = Uri.UnescapeDataString(url);
        var hash = decoded.LastIndexOf('#');
        return hash >= 0 && hash < decoded.Length - 1 ? decoded[(hash + 1)..] : Path.GetFileNameWithoutExtension(decoded);
    }

    private sealed record ChannelImage(List<string> Names, string? Image, bool Layered);

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];
}
