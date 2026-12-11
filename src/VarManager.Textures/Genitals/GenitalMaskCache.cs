using System.Security.Cryptography;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Genitals;

/// <summary>The three inputs of the genital masks, as images, with the SHA-256 of each file's bytes.</summary>
public sealed class GenitalMaskSources
{
    private readonly Func<PlanarImage> _template, _torso, _genitals;

    public GenitalMaskSources(string templateHash, string torsoHash, string genitalsHash,
        Func<PlanarImage> template, Func<PlanarImage> torso, Func<PlanarImage> genitals)
    {
        TemplateHash = templateHash;
        TorsoHash = torsoHash;
        GenitalsHash = genitalsHash;
        _template = template;
        _torso = torso;
        _genitals = genitals;
    }

    public string TemplateHash { get; }

    public string TorsoHash { get; }

    public string GenitalsHash { get; }

    public PlanarImage LoadTemplate() => _template();

    public PlanarImage LoadTorso() => _torso();

    public PlanarImage LoadGenitals() => _genitals();

    /// <summary>Sources from plain files (VaM's FemaleBase maps are read in place, never copied).</summary>
    public static GenitalMaskSources FromFiles(string template, string torso, string genitals) =>
        new(HashFile(template), HashFile(torso), HashFile(genitals),
            () => ImageIO.Load(template).Image, () => ImageIO.Load(torso).Image, () => ImageIO.Load(genitals).Image);

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}

/// <summary>
/// Caches built genital masks in a folder in app data (the Texture Studio's TextureCache), never in
/// the repo and never next to the inputs. One file per resolution; a resolution other than the
/// template's is resampled from the cached full-size build.
/// </summary>
/// <remarks>
/// The <see cref="CacheFile"/> format the UV caches use. The key holds the SHA-256 of the template,
/// torsoD and genitalsD bytes, the options and the resolution, so a changed file or a tuned option is
/// a miss. Values are stored as raw floats: a hit gives exactly what building gives, so job outputs
/// are byte-identical either way.
/// </remarks>
public sealed class GenitalMaskCache
{
    /// <summary>Bump when the algorithm or the file layout changes.</summary>
    private const int FormatVersion = 1;

    private static readonly byte[] Magic = "VMGENM01"u8.ToArray();

    public GenitalMaskCache(string folder) => Folder = Path.GetFullPath(folder);

    public string Folder { get; }

    /// <summary>The masks from the cache, or built (and resampled), then saved.</summary>
    public GenitalMaskSet GetOrBuild(GenitalMaskSources sources, int resolution, GenitalMaskOptions? options = null)
    {
        options ??= GenitalMaskOptions.Default;
        var path = PathFor(sources, resolution, options, out var key);
        if (Read(path, key, resolution) is { } cached)
            return cached;

        var masks = BuildOrResample(sources, resolution, options);
        Write(path, key, masks);
        return masks;
    }

    private GenitalMaskSet BuildOrResample(GenitalMaskSources sources, int resolution, GenitalMaskOptions options)
    {
        var template = sources.LoadTemplate();
        if (template.Width == resolution)
            return GenitalMaskBuilder.Build(template, sources.LoadTorso(), sources.LoadGenitals(), options);
        var full = template.Width;
        return GetOrBuild(sources, full, options).Resample(resolution);
    }

    /// <summary>True when the masks at this resolution are cached.</summary>
    public bool Contains(GenitalMaskSources sources, int resolution, GenitalMaskOptions? options = null)
    {
        var path = PathFor(sources, resolution, options ?? GenitalMaskOptions.Default, out var key);
        return Read(path, key, resolution) is not null;
    }

    private string PathFor(GenitalMaskSources sources, int resolution, GenitalMaskOptions options, out string key)
    {
        key = $"v{FormatVersion}|{sources.TemplateHash}|{sources.TorsoHash}|{sources.GenitalsHash}|{options.Signature}|{resolution}";
        return Path.Combine(Folder, $"genital-masks-{resolution}-{CacheFile.KeyHash(key)}.bin");
    }

    private static void Write(string path, string key, GenitalMaskSet masks) =>
        CacheFile.Write(path, Magic, key, writer =>
        {
            writer.Write(masks.Resolution);
            writer.Write(masks.Holes);
            writer.Write(masks.Islands.Count);
            foreach (var island in masks.Islands)
            {
                writer.Write(island.Area);
                writer.Write(island.X0);
                writer.Write(island.Y0);
                writer.Write(island.X1);
                writer.Write(island.Y1);
                writer.Write(island.MeanDeltaE);
                writer.Write(island.Inner);
            }
            CacheFile.WriteFloats(writer, masks.Graft);
            CacheFile.WriteFloats(writer, masks.Inner);
            CacheFile.WriteFloats(writer, masks.Ring);
            CacheFile.WriteFloats(writer, masks.Opening);
        });

    private static GenitalMaskSet? Read(string path, string key, int resolution) =>
        CacheFile.TryRead(path, Magic, key, reader =>
        {
            var stored = reader.ReadInt32();
            if (stored != resolution || stored is < 1 or > 16384)
                throw new InvalidDataException($"Resolution {stored} doesn't match {resolution}.");
            var holes = reader.ReadInt32();
            var count = reader.ReadInt32();
            if (count is < 0 or > 10000)
                throw new InvalidDataException("Bad island count.");
            var islands = new List<GenitalIsland>(count);
            for (var i = 0; i < count; i++)
                islands.Add(new GenitalIsland(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble(), reader.ReadBoolean()));
            var planes = new float[4][];
            for (var p = 0; p < 4; p++)
            {
                planes[p] = CacheFile.ReadFloats(reader, stored * stored);
                foreach (var v in planes[p])
                {
                    if (!(v >= 0f && v <= 1f))
                        throw new InvalidDataException("A mask value is outside 0..1.");
                }
            }
            return new GenitalMaskSet(stored, planes[0], planes[1], planes[2], planes[3], islands, holes);
        });
}
