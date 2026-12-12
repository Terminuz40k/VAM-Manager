using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using VarManager.Core.TextureSets;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;

namespace VarManager.App.TextureStudio;

/// <summary>The preview's modes (T9-3).</summary>
public static class PreviewModes
{
    /// <summary>One map, before and after, with a split slider.</summary>
    public const string Compare = "compare";

    /// <summary>The normal map lit by a light the user drags, optionally over the diffuse; before and after split too.</summary>
    public const string Relit = "relit";

    /// <summary>The neck seam straightened (SPEC 7.4): the seam strip sheet of the last Body swap run.</summary>
    public const string SeamStrip = "seam";
}

/// <summary>One map of a preview tile: the job's input (before) and the last run's output for it (after); either may be missing.</summary>
/// <param name="Map">"diffuse", "specular", "gloss" or "normal" (<see cref="TextureSlots"/>).</param>
/// <param name="Before">The input as the job names it (a file, or <c>…\x.var:/entry</c>), or null (Convert has no before in the same UV space).</param>
/// <param name="After">The output file of the last run, or null before a run.</param>
public sealed record PreviewMapSource(string Map, string? Before, string? After);

/// <summary>A tile the preview can show, with its maps.</summary>
public sealed record PreviewTile(string Zone, string Label, IReadOnlyList<PreviewMapSource> Maps)
{
    public PreviewMapSource? Map(string map) => Maps.FirstOrDefault(m => m.Map == map);

    public bool HasAfter => Maps.Any(m => m.After is not null);
}

/// <summary>Everything the preview can show for a tab's job now.</summary>
/// <param name="SeamStrip">The last run's seam strip sheet (Body swap), or null.</param>
public sealed record PreviewSources(IReadOnlyList<PreviewTile> Tiles, string? SeamStrip, NormalConvention Convention)
{
    /// <summary>A line about what is shown (whose skin, when the run made several; a record that can't be read), or null.</summary>
    public string? Note { get; init; }

    public static readonly PreviewSources Empty = new([], null, NormalDefaults.VaM);
}

/// <summary>A map the tab knows the zone and type of: a map of the look or the body set, as the job reads it.</summary>
public sealed record PreviewKnownMap(string Input, string Zone, string Map);

/// <summary>
/// Builds a tab's <see cref="PreviewSources"/> (T9-3): before = the job's inputs that are maps of the
/// look or body set; after = the files the last run of this job wrote for them. The handlers name a
/// map they write after the input it came from (<c>torsoD_tone_3fa91c.png</c>, then
/// <c>torsoD_tone_3fa91c_neckseam_0b12de.png</c>), so the newest step of the chain is the after.
/// Convert writes new tiles (<c>&lt;name&gt;_torso_N_&lt;hash&gt;.png</c>) with no before in the same UV space.
/// </summary>
public static partial class PreviewSourceBuilder
{
    /// <summary>The suffixes of the maps the studio's jobs write (not overlays, masks, reports or sheets).</summary>
    private static readonly string[] MapSuffixes = ["tone", "neckseam", "clean", "brows", "nobrow"];

    private static readonly string[] PreviewMaps = [TextureSlots.Diffuse, TextureSlots.Specular, TextureSlots.Gloss, TextureSlots.Normal];

    [GeneratedRegex(@"^(?<rest>(?:_(?:tone|neckseam|clean|brows|nobrow)_[0-9a-f]{6})+)\.png$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChainPattern();

    [GeneratedRegex(@"_(?<zone>face|torso|limbs|genitals)_(?<map>[DNSG])_[0-9a-f]{6}\.png$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ConvertPattern();

    /// <param name="known">The maps the tab knows, best first: for a zone and map type the first one the job reads wins.</param>
    /// <param name="outputs">The last run's files (full paths).</param>
    /// <param name="seamStripPattern">A file name pattern for the seam strip sheet, or null when the tab has none.</param>
    public static PreviewSources Build(JobFile? job, IReadOnlyList<PreviewKnownMap> known, IReadOnlyList<string> outputs, string? seamStripPattern = null)
    {
        var convention = Convention(job);
        var pngs = outputs.Where(o => o.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList();
        var tiles = new List<PreviewTile>();
        if (job is not null)
        {
            var inputs = new HashSet<string>(job.Inputs, StringComparer.OrdinalIgnoreCase);
            foreach (var zone in TextureSlots.Zones)
            {
                var maps = new List<PreviewMapSource>();
                foreach (var map in PreviewMaps)
                {
                    var match = known.Where(k => k.Zone == zone && k.Map == map && inputs.Contains(k.Input))
                        .Select(k => new PreviewMapSource(map, k.Input, AfterFor(Stem(k.Input), pngs)))
                        .OrderByDescending(m => m.After is not null) // the edited one, when two sets give this slot
                        .FirstOrDefault();
                    if (match is not null)
                        maps.Add(match);
                }
                if (maps.Count > 0)
                    tiles.Add(new PreviewTile(zone, Label(zone), maps));
            }
        }

        // Convert: the tiles it wrote, after only. A run that names its files after the sources says which is
        // which in its record (T11-10): the first skin's tiles show, those whose files are still there.
        string? note = null;
        if (tiles.Count == 0 && ConvertRecord.ReadAll(outputs).LastOrDefault() is { Record: { } record } found)
        {
            var there = record.SkinSets.Select((set, i) => (Maps: set.Maps.Where(m => File.Exists(Path.Combine(found.Folder, m.File))).ToList(), Index: i)).FirstOrDefault(s => s.Maps.Count > 0);
            var maps = there.Maps ?? [];
            if (maps.Count > 0 && record.SeveralSkins() is { } several)
                note = $"This run made {several}. {record.SkinLabels()[there.Index]}'s maps are shown.";
            foreach (var zone in maps.Select(m => m.Tile).Distinct().Where(TextureSlots.Zones.Contains).OrderBy(z => TextureSlots.Order(z, TextureSlots.Diffuse)))
            {
                var ofTile = PreviewMaps.Select(map => (Map: map, File: maps.FirstOrDefault(m => m.Tile == zone && m.Map == map)?.File))
                    .Where(m => m.File is not null).Select(m => new PreviewMapSource(m.Map, null, Path.Combine(found.Folder, m.File!))).ToList();
                if (ofTile.Count > 0)
                    tiles.Add(new PreviewTile(zone, Label(zone), ofTile));
            }
        }
        if (tiles.Count == 0)
        {
            if (ConvertRecord.HasUnreadable(outputs))
                note = ConvertRecord.UnreadableText;
            foreach (var group in pngs.Select(p => (Path: p, Match: ConvertPattern().Match(Path.GetFileName(p))))
                         .Where(x => x.Match.Success)
                         .GroupBy(x => x.Match.Groups["zone"].Value.ToLowerInvariant())
                         .OrderBy(g => TextureSlots.Order(g.Key, TextureSlots.Diffuse)))
            {
                var maps = new List<PreviewMapSource>();
                foreach (var map in PreviewMaps)
                {
                    var letter = map == TextureSlots.Normal ? "N" : map[..1].ToUpperInvariant();
                    var file = group.Where(x => string.Equals(x.Match.Groups["map"].Value, letter, StringComparison.OrdinalIgnoreCase))
                        .Select(x => x.Path).OrderByDescending(Newest).FirstOrDefault();
                    if (file is not null)
                        maps.Add(new PreviewMapSource(map, null, file));
                }
                if (maps.Count > 0)
                    tiles.Add(new PreviewTile(group.Key, Label(group.Key), maps));
            }
        }

        string? strip = null;
        if (seamStripPattern is not null)
        {
            strip = pngs.Where(p => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(seamStripPattern, Path.GetFileName(p)))
                .OrderByDescending(Newest).FirstOrDefault();
        }
        return new PreviewSources(tiles, strip, convention) { Note = note };
    }

    /// <summary>
    /// The output that is the end of the chain of maps made from the input named <paramref name="stem"/>:
    /// <c>stem_tone_xxxxxx.png</c>, <c>stem_tone_xxxxxx_neckseam_xxxxxx.png</c>…, the longest chain winning,
    /// then a regrown brow (<c>_brows</c>) over a removed one, then the newest file. Null when the run wrote none.
    /// </summary>
    public static string? AfterFor(string stem, IEnumerable<string> outputs)
    {
        string? best = null;
        (int Steps, int Rank, DateTime Time) bestKey = default;
        foreach (var output in outputs)
        {
            var name = Path.GetFileName(output);
            if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
                continue;
            var match = ChainPattern().Match(name[stem.Length..]);
            if (!match.Success)
                continue;
            var rest = match.Groups["rest"].Value;
            var steps = rest.Count(c => c == '_') / 2;
            var rank = rest.Contains("_brows_", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            var key = (steps, rank, Newest(output));
            if (best is null || key.CompareTo(bestKey) > 0)
            {
                best = output;
                bestKey = key;
            }
        }
        return best;
    }

    /// <summary>The files to look for afters in: the last run's when it wrote any, else what the job's folder holds (a run from an earlier session).</summary>
    public static IReadOnlyList<string> OutputFiles(string? folder, IReadOnlyList<string>? runFiles)
    {
        if (runFiles is { Count: > 0 })
            return runFiles;
        try
        {
            if (folder is not null && Directory.Exists(folder))
                return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                    .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || ConvertRecord.IsRecord(f)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return [];
    }

    /// <summary>The file name without extension of an input (<c>…\x.var:/Custom/…/torsoD.png</c> gives <c>torsoD</c>), as handlers name their outputs.</summary>
    public static string Stem(string input)
    {
        var p = input.Replace('\\', '/');
        return Path.GetFileNameWithoutExtension(p[(p.LastIndexOf('/') + 1)..]);
    }

    private static NormalConvention Convention(JobFile? job)
    {
        var value = job?.Parameters["normalConvention"]?.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? job.Parameters["normalConvention"]!.GetValue<string>() : null;
        return string.Equals(value, "opengl", StringComparison.OrdinalIgnoreCase) ? NormalConvention.OpenGL : NormalDefaults.VaM;
    }

    private static string Label(string zone) => char.ToUpperInvariant(zone[0]) + zone[1..];

    private static DateTime Newest(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return DateTime.MinValue;
        }
    }
}

/// <summary>What to render: the preview's state when a render was asked for.</summary>
public sealed record PreviewRequest(
    PreviewTile? Tile,
    string Mode,
    string Map,
    PreviewRect Rect,
    int ViewWidth,
    int ViewHeight,
    double Azimuth,
    double Elevation,
    bool Albedo,
    NormalConvention Convention,
    string? SeamStrip);

/// <summary>A rendered preview: before and after (either may be missing), or a line saying why there is nothing.</summary>
/// <param name="Detail">What the frame shows when it isn't plain before and after (only the diffuse changed, say); null otherwise.</param>
public sealed record PreviewFrame(BitmapSource? Before, BitmapSource? After, string? Message, TimeSpan Elapsed, string? Detail = null)
{
    public static PreviewFrame Note(string message) => new(null, null, message, TimeSpan.Zero);
}

/// <summary>
/// Renders previews off the UI thread (T9-3) with the crop fast path (<see cref="PreviewCrop"/>):
/// maps are decoded once into <see cref="PreviewImageCache"/>, then each render samples only the part
/// on screen at the size on screen and lights it. Never writes anything.
/// </summary>
public sealed class StudioPreviewRenderer(PreviewImageCache cache)
{
    /// <summary>The status line for the seam strip; the mode's tooltip says the same.</summary>
    public const string SeamStripText =
        "The last run's seam strip sheet: for each map the neck band before, then after (face above the line, torso below), and the step along the seam (red before, green after). Wheel or drag to scroll.";

    public PreviewImageCache Cache { get; } = cache;

    public PreviewFrame Render(PreviewRequest request, CancellationToken cancellation)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var lease = Cache.Use();
        if (request.Mode == PreviewModes.SeamStrip)
        {
            if (request.SeamStrip is null)
                return PreviewFrame.Note("Run Body swap with Neck seam on to see the seam strip: the neck band from the face and the torso, before and after.");
            var strip = ImageIO.ToBitmap(SheetImages.ToRgb(lease.Image(Key(request.SeamStrip), () => Load(request.SeamStrip))));
            return new PreviewFrame(null, strip, null, clock.Elapsed, SeamStripText);
        }
        if (request.Tile is not { } tile)
            return PreviewFrame.Note("The preview shows the tile once the job is built.");

        var isRelitMode = request.Mode == PreviewModes.Relit;
        var relit = isRelitMode || request.Map == TextureSlots.Normal;
        var source = isRelitMode ? tile.Map(TextureSlots.Normal) : tile.Map(request.Map);
        if (source is null)
        {
            return PreviewFrame.Note(isRelitMode
                ? $"The {tile.Label.ToLowerInvariant()} has no normal map to light."
                : $"The {tile.Label.ToLowerInvariant()} has no {request.Map} map.");
        }
        // The diffuse colours the surface only in Relit; a normal map in Before / after is lit grey, so it shows the relief alone.
        var diffuse = request.Albedo && isRelitMode ? tile.Map(TextureSlots.Diffuse) : null;

        BitmapSource? Side(string? file, string? albedoFile)
        {
            if (file is null)
                return null;
            cancellation.ThrowIfCancellationRequested();
            PlanarImage image = relit
                ? lease.Slopes(Key(file), request.Convention, () => Load(file))
                : lease.Image(Key(file), () => Load(file));
            cancellation.ThrowIfCancellationRequested();
            var (_, _, tw, th) = request.Rect.Texels(image.Width, image.Height);
            var (w, h) = PreviewCrop.OutputSize(tw, th, request.ViewWidth, request.ViewHeight);
            PlanarImage shown;
            if (relit)
            {
                var albedo = albedoFile is null ? null : lease.Image(Key(albedoFile), () => Load(albedoFile));
                cancellation.ThrowIfCancellationRequested();
                shown = PreviewCrop.Relit(image, request.Rect, w, h, request.Azimuth, request.Elevation, albedo);
            }
            else
            {
                shown = SheetImages.ToRgb(PreviewCrop.Sample(image, request.Rect, w, h));
            }
            cancellation.ThrowIfCancellationRequested();
            return ImageIO.ToBitmap(shown);
        }

        var before = Side(source.Before, diffuse?.Before ?? diffuse?.After);
        string? detail = null;
        BitmapSource? after;
        if (source.After is not null)
        {
            after = Side(source.After, diffuse?.After ?? diffuse?.Before);
        }
        else if (isRelitMode && tile.Map(TextureSlots.Diffuse)?.After is not null)
        {
            // The run changed the diffuse only (a tone match, brows on the diffuse): the same relief over the new colour.
            if (diffuse is not null)
            {
                after = Side(source.Before, diffuse.After);
                detail = "The run left the normal map as it was: after is the same relief lit over the new diffuse";
            }
            else
            {
                after = null;
                detail = "The run changed only the diffuse: tick Diffuse as colour to see it lit";
            }
        }
        else
        {
            after = null;
            if (tile.HasAfter)
                detail = $"The run left the {(isRelitMode ? TextureSlots.Normal : request.Map)} map as it was";
        }
        return new PreviewFrame(before, after, null, clock.Elapsed, detail);
    }

    /// <summary>The cache key: the input plus its file's size and time, so a loose file changed on disk is read again.</summary>
    internal static string Key(string source)
    {
        var file = FileOf(source);
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? $"{source}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : source;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return source;
        }
    }

    private static string FileOf(string source)
    {
        var marker = source.IndexOf(".var:/", StringComparison.OrdinalIgnoreCase);
        return marker > 0 ? source[..(marker + 4)] : source;
    }

    /// <summary>
    /// Decodes a map: a plain file, or an entry of a .var (read only, through the job runner's input
    /// reader). A plain file is read into memory first, sharing delete, so a preview never keeps a file
    /// open or stops the user (or a run) from removing it.
    /// </summary>
    private static PlanarImage Load(string source)
    {
        if (!File.Exists(source))
            return JobInput.Resolve(source, Path.GetTempPath(), null).LoadImage().Image;
        byte[] bytes;
        using (var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bytes = new byte[file.Length];
            file.ReadExactly(bytes);
        }
        using var memory = new MemoryStream(bytes, writable: false);
        return ImageIO.Load(memory).Image;
    }
}
