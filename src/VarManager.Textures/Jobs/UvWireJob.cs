using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "uv-wire": the UV wireframe and seam overlay of one VaM tile as a PNG (docs/phase2/SPEC.md 4.3,
/// 11), <c>&lt;tile&gt;_uvwire_&lt;hash&gt;.png</c>.
/// </summary>
/// <remarks>
/// Inputs, in order: the figure .dsf (Genesis2Female.dsf), its UV set .dsf, and optionally the
/// genitalia graft .dsf and its UV set (needed for the genitals tile and the torso|genitals seam).
/// The .dsf files must be plain files (the user's DAZ library). One more input that isn't a .dsf
/// is a background picture (a VaM UV template or a texture) the size of the tile.
/// <para>
/// Parameters: <c>tile</c> (face, torso, limbs, genitals; required), <c>resolution</c> (default: the
/// background's size, else 4096), <c>seams</c> (true: draw the seam table, default), <c>cache</c>
/// (a folder for the UV map and seam table caches; leaves the output unchanged).
/// </para>
/// </remarks>
public sealed class UvWireJob : IJobHandler
{
    public const string TypeName = "uv-wire";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["tile", "resolution", "seams", "cache"];

    public void Run(JobContext context)
    {
        try
        {
            RunChecked(context);
        }
        catch (Daz.DsfFormatException e)
        {
            throw new JobException("uv-wire: " + e.Message, e);
        }
        catch (InvalidOperationException e)
        {
            // The UV caches refuse a folder that overlaps the DAZ library (texture rule 1).
            throw new JobRefusedException("uv-wire: " + e.Message);
        }
    }

    private static void RunChecked(JobContext context)
    {
        var dsf = context.Inputs.Where(i => IsDsf(i.Source)).ToList();
        var pictures = context.Inputs.Where(i => !IsDsf(i.Source)).ToList();
        if (dsf.Count is not (2 or 4))
            throw new JobException($"uv-wire: give the figure .dsf and its UV set .dsf, optionally followed by the genitalia graft .dsf and its UV set ({dsf.Count} .dsf inputs given).");
        if (pictures.Count > 1)
            throw new JobException("uv-wire: at most one background picture.");
        foreach (var input in dsf)
        {
            if (input.FilePath is null)
                throw new JobException($"uv-wire: \"{input.Source}\": .dsf inputs must be plain files.");
        }

        var tileName = context.Parameters.GetString("tile", null) ?? throw new JobException("uv-wire: set the \"tile\" parameter (face, torso, limbs or genitals).");
        var tiles = VamTileTable.Default;
        VamTile tile;
        try
        {
            tile = tiles[tileName];
        }
        catch (KeyNotFoundException e)
        {
            throw new JobException("uv-wire: " + e.Message);
        }

        var background = pictures.Count == 1 ? pictures[0].LoadImage().Image : null;
        var resolution = context.Parameters.GetInt("resolution", background?.Width ?? 4096);
        if (resolution is < 16 or > 16384)
            throw new JobException($"uv-wire: resolution {resolution} is out of range (16 to 16384).");
        if (background is not null && (background.Width != resolution || background.Height != resolution))
            throw new JobException($"uv-wire: the background is {background.Width}x{background.Height}; the tile is {resolution}x{resolution}.");

        var figure = new UvMapSource(dsf[0].FilePath!, dsf[1].FilePath!);
        var genitalia = dsf.Count == 4 ? new UvMapSource(dsf[2].FilePath!, dsf[3].FilePath!) : null;
        var tileSource = tile.Mesh == VamTile.GenitaliaMesh
            ? genitalia ?? throw new JobException("uv-wire: the genitals tile needs the genitalia graft .dsf and its UV set as inputs 3 and 4.")
            : figure;

        var cacheFolder = context.Parameters.GetString("cache", null) is { } cache
            ? Path.GetFullPath(cache, context.BaseFolder)
            : null;
        if (cacheFolder is not null)
            OutputRules.CheckFolder(cacheFolder, context.Inputs.SelectMany(i => i.ProtectedFolders));
        var maps = cacheFolder is null
            ? UvTileMapBuilder.Build(tileSource.Geometry, tileSource.UvSet, tile, resolution)
            : new UvMapCache(cacheFolder).GetOrBuild(tileSource, tile, resolution);
        SeamTable? seams = null;
        if (context.Parameters.GetBool("seams", true))
        {
            seams = cacheFolder is null
                ? SeamTableBuilder.Build(figure.Geometry, figure.UvSet, tiles, resolution, genitalia?.Geometry, genitalia?.UvSet)
                : new SeamTableCache(cacheFolder).GetOrBuild(figure, tiles, resolution, genitalia);
        }

        context.Output.WritePng($"{tile.Name}_uvwire", UvWire.Render(maps, seams, background));
    }

    private static bool IsDsf(string source) => source.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase);
}
