using System.Collections.Concurrent;
using System.IO;
using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.App.TextureStudio;

/// <summary>A painted layer as a refresh takes it on the UI thread.</summary>
/// <param name="Values">A copy of the mask when it changed since it was last saved (or is to be mirrored); null otherwise.</param>
/// <param name="NeedsRegionPreview">The layer has no preview of its generated region yet.</param>
internal sealed record LayerState(string Role, int Resolution, int Version, byte[]? Values, string? SavedFile, string? Region, string Op, bool NeedsRegionPreview);

/// <summary>What a refresh did with one layer, off the UI thread.</summary>
internal sealed class LayerDone
{
    /// <summary>The mask's version the refresh worked from.</summary>
    public int Version { get; init; }

    /// <summary>The painting's file name in the masks folder ("" when nothing is painted), or null when it wasn't worked out.</summary>
    public string? File { get; set; }

    /// <summary>The file the job reads for the layer: the painting, or the painting applied to its region; "" for none.</summary>
    public string? Effective { get; set; }

    /// <summary>The mask read from the stored file (a new look or tile).</summary>
    public byte[]? Loaded { get; set; }

    /// <summary>The stored entry whose painting couldn't be read (the layer starts empty), or null.</summary>
    public CleanupMask? Unreadable { get; set; }

    /// <summary>The mask with its mirror image added.</summary>
    public byte[]? Mirrored { get; set; }

    /// <summary>The generated region at the preview's size.</summary>
    public byte[]? RegionPreview { get; set; }
}

/// <summary>The painted masks after a refresh: per role, for the look and tile <see cref="Key"/>.</summary>
internal sealed record MaskResult(string? Key, int Resolution, IReadOnlyDictionary<string, LayerDone> Layers, string? Notice, string? MirrorProblem);

/// <summary>
/// The painted masks' part of a Cleanup refresh (T9-2b), run off the UI thread: reads a look's stored
/// masks, saves changed ones (PNG named by content hash, in the studio's masks folder in app data),
/// mirrors one through the 3D surface (<see cref="MaskMirror"/>, from the figure's UV maps at run time)
/// and applies a painting to the generated region it is painted over.
/// </summary>
internal sealed class MaskPlan(
    string? key,
    string folder,
    IReadOnlyList<CleanupMask>? load,
    IReadOnlyList<LayerState> layers,
    string? mirrorRole,
    string? rulesPath,
    ConcurrentDictionary<string, string> effectiveFiles,
    ConcurrentDictionary<string, byte[]> regionPreviews)
{
    /// <summary>The smallest tile the masks work on (the mask jobs' limit).</summary>
    public const int MinResolution = 16;

    public string Folder => folder;

    /// <summary>The layer of <paramref name="role"/> as the refresh took it, or null.</summary>
    public LayerState? State(string role) => layers.FirstOrDefault(l => string.Equals(l.Role, role, StringComparison.OrdinalIgnoreCase));

    public static string LabelOf(string role) => role == MaskRoles.Region ? "donor area" : role;

    /// <summary>Copies a mask to the other side: the genitals tile is symmetric about its middle column (T7-8).</summary>
    internal static float[] MirrorAcross(float[] mask, int n)
    {
        var result = (float[])mask.Clone();
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
                result[y * n + x] = Math.Max(mask[y * n + x], mask[y * n + n - 1 - x]);
        }
        return result;
    }

    /// <param name="figure">The G2F figure and its UV set; not read for the genitals tile.</param>
    /// <param name="genitals">The genitals tile's layout files (T7-8); null for the other tiles.</param>
    public MaskResult Run(int resolution, string figure, string uvSet, string tile, string cache, List<string> problems, GenitalLayoutFiles? genitals = null)
    {
        var done = new Dictionary<string, LayerDone>(StringComparer.OrdinalIgnoreCase);
        string? notice = null;
        string? mirrorProblem = null;
        UvMapSource? source = null;
        UvTileMaps? maps = null;
        MaskRuleSet? rules = null;
        UvMapSource Source() => source ??= MaskSourceFiles.Open(figure, uvSet);
        UvTileMaps Maps() => maps ??= new UvMapCache(cache).GetOrBuild(Source(), MaskSourceFiles.FigureTile(tile), resolution);
        MaskRuleSet Rules() => rules ??= rulesPath is null ? MaskRuleSet.Default : MaskRuleSet.Load(rulesPath);
        GenitalCleanLayout? layout = null;
        GenitalCleanLayout Layout() => layout ??= GenitalCleanLayout.Open(
            GenitalMaskSources.FromFiles(genitals!.Template, genitals.Torso, genitals.Genitals), (genitals.Template, genitals.Torso, genitals.Genitals), resolution, cache);
        float[] Generated(string region) => genitals is not null ? Layout().Region(region) : new RegionMaskCache(cache).GetOrGenerate(Source(), MaskSourceFiles.FigureTile(tile), Maps(), region, Rules())[0];
        var n = resolution * resolution;

        foreach (var state in layers)
        {
            var role = state.Role;
            var label = LabelOf(role);
            var result = new LayerDone { Version = state.Version };
            byte[]? values = null;
            string file;
            if (load is not null)
            {
                // A look and tile just picked: its stored painting, at this tile's size.
                values = new byte[n];
                file = "";
                if (load.FirstOrDefault(m => string.Equals(m.Role, role, StringComparison.OrdinalIgnoreCase)) is { File.Length: > 0 } stored)
                {
                    var path = Path.Combine(folder, Path.GetFileName(stored.File));
                    try
                    {
                        values = MaskFiles.Load(path, resolution);
                        file = stored.Resolution == resolution ? Path.GetFileName(stored.File) : MaskFiles.Save(folder, role, resolution, values);
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        values = new byte[n];
                        result.Unreadable = stored;
                        notice =$"Your painted {label} mask ({path}) couldn't be read ({e.Message}), so it starts empty. The file is left as it is.";
                    }
                }
                result.Loaded = values;
            }
            else if (state.Resolution != resolution)
            {
                // The layers are another size: the tab reads the stored masks again at this size.
                continue;
            }
            else if (state.Values is not null)
            {
                values = state.Values;
                file = HasPaint(values) ? MaskFiles.Save(folder, role, resolution, values) : "";
            }
            else
            {
                file = state.SavedFile ?? "";
            }

            if (string.Equals(mirrorRole, role, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    values ??= file.Length == 0 ? new byte[n] : MaskFiles.Load(Path.Combine(folder, file), resolution);
                    var mirrored = PaintedMask.FromPlane(genitals is not null
                        ? MirrorAcross(ToPlane(values), resolution)
                        : MaskMirror.Mirror(Maps(), ToPlane(values), MirrorMode.Add));
                    file = HasPaint(mirrored) ? MaskFiles.Save(folder, role, resolution, mirrored) : "";
                    values = mirrored;
                    result.Mirrored = mirrored;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    mirrorProblem = $"The {label} mask couldn't be mirrored: {e.Message}";
                }
            }
            result.File = file;

            if (state.Region is not { } region)
            {
                result.Effective = file;
            }
            else
            {
                try
                {
                    var context = genitals is not null ? $"{genitals.Key}|{tile}|{resolution}|{region}" : $"{Path.GetFullPath(figure)}|{Path.GetFullPath(uvSet)}|{tile}|{resolution}|{Rules().Hash}|{region}";
                    float[]? generated = null;
                    if (state.NeedsRegionPreview || load is not null)
                        result.RegionPreview = regionPreviews.GetOrAdd(context, _ => PaintedMask.PreviewOf(generated ??= Generated(region), resolution));
                    var effectiveKey = $"{context}|{state.Op}|{file}";
                    if (!effectiveFiles.TryGetValue(effectiveKey, out var effective))
                    {
                        generated ??= Generated(region);
                        var painted = file.Length == 0 ? new float[n] : ToPlane(values ?? MaskFiles.Load(Path.Combine(folder, file), resolution));
                        var applied = PaintedMask.FromPlane(ManualMasks.Apply(generated, painted, ManualMasks.ParseOp(state.Op)));
                        effective = HasPaint(applied) ? MaskFiles.Save(folder, role, resolution, applied) : "";
                        effectiveFiles[effectiveKey] = effective;
                    }
                    result.Effective = effective;
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    problems.Add($"The generated region {region} under the {label} mask couldn't be made: {e.Message}");
                }
            }
            done[role] = result;
        }
        return new MaskResult(key, resolution, done, notice, mirrorProblem);
    }

    private static bool HasPaint(byte[] values) => values.AsSpan().IndexOfAnyExcept((byte)0) >= 0;

    private static float[] ToPlane(byte[] values)
    {
        var plane = new float[values.Length];
        for (var i = 0; i < plane.Length; i++)
            plane[i] = values[i] / 255f;
        return plane;
    }
}
