using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Converter;

/// <summary>What one image of a texture set is, for the bulk set job (T11-13).</summary>
public enum SetKind
{
    /// <summary>The plain diffuse image of a route map (face, torso, limbs; head, body, arms, legs).</summary>
    Diffuse,

    /// <summary>A make-up face (or another alternative diffuse of one map): converted as its own output set.</summary>
    Makeup,

    /// <summary>A lip map: a face-layout image, black except a small area round the mouth. Converted through the face route.</summary>
    Lips,

    /// <summary>An eye map: converted on its own into VaM's eye layout (T11-11), diffuse only.</summary>
    Eyes,

    Normal,
    Bump,
    Specular,
    Gloss,
    Roughness,

    /// <summary>Not converted: teeth, mouth, a map type the converter doesn't read, an image matching nothing.</summary>
    Skip,
}

/// <summary>
/// The class of one image: its kind and, for every kind but <see cref="SetKind.Eyes"/> and
/// <see cref="SetKind.Skip"/>, the route map it belongs to. Written in job files as
/// <c>kind:map</c> (<c>diffuse:face</c>, <c>makeup:face</c>, <c>bump:torso</c>) or <c>kind</c> (<c>eyes</c>, <c>skip</c>).
/// </summary>
public sealed record SetClass(SetKind Kind, string? Map)
{
    public static readonly SetClass Eyes = new(SetKind.Eyes, null);
    public static readonly SetClass Skip = new(SetKind.Skip, null);

    /// <summary>True for the kinds that belong to a route map.</summary>
    public static bool HasMap(SetKind kind) => kind is not (SetKind.Eyes or SetKind.Skip);

    /// <summary>The map type a class converts as: makeup and lips are diffuse images; null for eyes and skip.</summary>
    public MapType? Type => Kind switch
    {
        SetKind.Diffuse or SetKind.Makeup or SetKind.Lips => MapType.Diffuse,
        SetKind.Normal => MapType.Normal,
        SetKind.Bump => MapType.Bump,
        SetKind.Specular => MapType.Specular,
        SetKind.Gloss => MapType.Gloss,
        SetKind.Roughness => MapType.Roughness,
        _ => null,
    };

    /// <summary>The class of a map type (diffuse is the plain diffuse).</summary>
    public static SetKind KindOf(MapType type) => type switch
    {
        MapType.Diffuse => SetKind.Diffuse,
        MapType.Normal => SetKind.Normal,
        MapType.Bump => SetKind.Bump,
        MapType.Specular => SetKind.Specular,
        MapType.Gloss => SetKind.Gloss,
        MapType.Roughness => SetKind.Roughness,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    public override string ToString() => Map is null ? Name(Kind) : $"{Name(Kind)}:{Map}";

    /// <summary>A label for people: "face diffuse", "makeup / variant (face)", "eye map".</summary>
    public string Label => Kind switch
    {
        SetKind.Diffuse => $"{Map} diffuse",
        SetKind.Makeup => $"makeup / variant ({Map})",
        SetKind.Lips => $"lip map ({Map})",
        SetKind.Eyes => "eye map",
        SetKind.Skip => "skip",
        _ => $"{Map} {Name(Kind)}",
    };

    public static string Name(SetKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>
    /// Reads <c>kind[:map]</c> for <paramref name="route"/>: the kind must be known, the map one of the
    /// route's maps (case-insensitive, written as the route spells it), and given exactly when the kind
    /// needs one. Throws <see cref="FormatException"/> with a message for the user.
    /// </summary>
    public static SetClass Parse(string text, TileTable route)
    {
        var colon = text.IndexOf(':');
        var kindText = (colon < 0 ? text : text[..colon]).Trim();
        var mapText = colon < 0 ? null : text[(colon + 1)..].Trim();
        if (kindText.Length == 0 || char.IsDigit(kindText[0]) || !Enum.TryParse<SetKind>(kindText, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
            throw new FormatException($"unknown class \"{text}\"; classes are {string.Join(", ", Enum.GetValues<SetKind>().Select(Name))}, most followed by :<map>.");
        if (!HasMap(kind))
        {
            if (!string.IsNullOrEmpty(mapText))
                throw new FormatException($"the class {Name(kind)} takes no map (\"{text}\").");
            return kind == SetKind.Eyes ? Eyes : Skip;
        }
        if (string.IsNullOrEmpty(mapText))
            throw new FormatException($"the class {Name(kind)} needs a map: {Name(kind)}:<map>, maps are {string.Join(", ", route.MapNames)}.");
        var map = route.MapNames.FirstOrDefault(m => string.Equals(m, mapText, StringComparison.OrdinalIgnoreCase))
            ?? throw new FormatException($"route {route.RouteId} has no {mapText} map; its maps are {string.Join(", ", route.MapNames)}.");
        return new SetClass(kind, map);
    }

    /// <summary>Every class the route allows, in a fixed order (for pickers): per map its kinds, then eyes and skip.</summary>
    public static IReadOnlyList<SetClass> All(TileTable route)
    {
        var all = new List<SetClass>();
        foreach (var kind in Enum.GetValues<SetKind>().Where(HasMap))
            all.AddRange(route.MapNames.Select(m => new SetClass(kind, m)));
        all.Add(Eyes);
        all.Add(Skip);
        return all;
    }
}

/// <summary>
/// Layout statistics of one image, measured on a copy at most <see cref="Size"/> px on a side
/// (texture rule 7: image statistics only, nothing derived from DAZ files).
/// </summary>
public sealed class SetImageStats
{
    /// <summary>The longest side of the copy the statistics are measured on.</summary>
    public const int Size = 128;

    /// <summary>The side of the luminance signature used to compare two images' layouts.</summary>
    public const int SignatureSize = 32;

    /// <summary>A texel whose brightest channel is below this counts as black.</summary>
    public const float BlackLevel = 0.08f;

    private SetImageStats(int width, int height, double black, double boxArea, double boxFill, double disc, float[] signature, float[] luma, int lumaWidth)
    {
        Width = width;
        Height = height;
        BlackFraction = black;
        NonBlackBoxArea = boxArea;
        NonBlackBoxFill = boxFill;
        EyePair = disc;
        Signature = signature;
        _luma = luma;
        _lumaWidth = lumaWidth;
    }

    private readonly float[] _luma;
    private readonly int _lumaWidth;

    /// <summary>The image's own size.</summary>
    public int Width { get; }

    public int Height { get; }

    /// <summary>The share of texels that are black.</summary>
    public double BlackFraction { get; }

    /// <summary>The bounding box of the non-black texels, as a share of the image (0 when all is black).</summary>
    public double NonBlackBoxArea { get; }

    /// <summary>The share of that box the non-black texels fill.</summary>
    public double NonBlackBoxFill { get; }

    /// <summary>
    /// How much the image holds a pair of eye discs, 0 to 1: two concentric discs of one size side by
    /// side with the same ring profile (see <c>EyePairScore</c>). An eye map's iris (and sclera) discs,
    /// one per eye, score high; skin maps have no such pair.
    /// </summary>
    public double EyePair { get; }

    /// <summary>The least spread (0 to 1 brightness, as a standard deviation) of a disc's ring means.</summary>
    public const double MinRingSpread = 0.05;

    /// <summary>
    /// The <see cref="EyePair"/> score from which an image counts as an eye map. On the samples: eye maps
    /// 0.90 to 0.97, except one whose sclera discs are half black (0.74, found by its name); skin maps
    /// at most 0.72 (a torso, its two breasts being a pair of round shapes).
    /// </summary>
    public const double EyePairLevel = 0.8;

    /// <summary>The luminance at <see cref="SignatureSize"/>², zero mean and unit spread (all zero for a flat image).</summary>
    public float[] Signature { get; }

    /// <summary>
    /// A lip map's layout: black except one small area (the mouth on the face layout). Most of the
    /// image black, the non-black texels inside a box of at most a sixth of the image, filling a fair
    /// part of it.
    /// </summary>
    public bool LooksLikeLipMap => BlackFraction >= 0.8 && NonBlackBoxArea is > 0.0005 and <= 0.16 && NonBlackBoxFill >= 0.35;

    /// <summary>
    /// An eye map's layout: a pair of large concentric discs alike (the iris discs, one per eye), and
    /// not a lip map. Names decide first, and the class can be changed in review.
    /// </summary>
    public bool LooksLikeEyeMap => !LooksLikeLipMap && EyePair >= EyePairLevel;

    /// <summary>
    /// The largest black share an eye map can have: its two iris discs alone, at the smallest size the pair
    /// test looks for (radius 12 % of the side), cover 9 % of the image. An image blacker than that whose
    /// highlights make a pair (a reflection map) is no eye map.
    /// </summary>
    public const double MaxEyeMapBlack = 0.91;

    /// <summary>True when enough of the image is painted to hold a pair of eye discs.</summary>
    public bool HasRoomForEyes => BlackFraction <= MaxEyeMapBlack;

    /// <summary>
    /// How alike two images' layouts are: the correlation of their luminance signatures (−1 to 1).
    /// A make-up face against its plain face is close to 1; a face against a torso is far lower.
    /// </summary>
    public double Similarity(SetImageStats other)
    {
        double sum = 0;
        for (var i = 0; i < Signature.Length; i++)
            sum += Signature[i] * other.Signature[i];
        return sum / Signature.Length;
    }

    /// <summary>
    /// How much two images of one layout differ: the mean brightness difference (0 to 1) of their small
    /// copies. Tells which of two heads a make-up face was painted on, which the correlation can't (both
    /// heads are all but alike there). Infinite when the copies differ in size.
    /// </summary>
    public double Difference(SetImageStats other)
    {
        if (_lumaWidth != other._lumaWidth || _luma.Length != other._luma.Length)
            return double.PositiveInfinity;
        double sum = 0;
        for (var i = 0; i < _luma.Length; i++)
            sum += Math.Abs(_luma[i] - other._luma[i]);
        return sum / _luma.Length;
    }

    /// <summary>Measures an image (any channel count; a fourth channel, alpha, darkens where it is low).</summary>
    public static SetImageStats Measure(PlanarImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var small = SheetImages.Fit(image, Size, Size);
        if (small.Width > Size || small.Height > Size)
            small = SheetImages.Shrink(small, 2);
        int w = small.Width, h = small.Height, n = w * h;
        var g = small.Channels >= 3 ? 1 : 0;
        var b = small.Channels >= 3 ? 2 : 0;
        float[] rp = small[0], gp = small[g], bp = small[b];
        float[]? ap = small.Channels >= 4 ? small[3] : null;
        int black = 0, nonBlack = 0;
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        var luma = new float[n];
        for (var i = 0; i < n; i++)
        {
            var a = ap is null ? 1f : Math.Clamp(ap[i], 0f, 1f);
            float r = rp[i] * a, gg = gp[i] * a, bb = bp[i] * a;
            var max = Math.Max(r, Math.Max(gg, bb));
            luma[i] = 0.2126f * r + 0.7152f * gg + 0.0722f * bb;
            if (max < BlackLevel)
            {
                black++;
                continue;
            }
            nonBlack++;
            int x = i % w, y = i / w;
            x0 = Math.Min(x0, x);
            x1 = Math.Max(x1, x);
            y0 = Math.Min(y0, y);
            y1 = Math.Max(y1, y);
        }
        var boxArea = nonBlack == 0 ? 0 : (double)(x1 - x0 + 1) * (y1 - y0 + 1);
        return new SetImageStats(image.Width, image.Height, (double)black / n, boxArea / n,
            nonBlack == 0 ? 0 : nonBlack / boxArea, EyePairScore(luma, w, h), BuildSignature(luma, w, h), luma, w);
    }

    /// <summary>
    /// The best pair of eye discs: two discs of one size side by side (centres on one row, at least a
    /// diameter apart), each concentric (the spread of its ring means over that spread plus the mean
    /// spread round each ring) and with the same ring profile as the other (correlation of the ring
    /// means). The pair's score is the lower of the two discs' scores, times that correlation; 0 when no
    /// pair has a profile correlation of at least 0.8. Centres on a 2-texel grid, disc radii 12, 18 and
    /// 24 % of the shorter side.
    /// </summary>
    private static double EyePairScore(float[] luma, int w, int h)
    {
        var side = Math.Min(w, h);
        var best = 0.0;
        foreach (var fraction in new[] { 0.12, 0.18, 0.24 })
        {
            var radius = (int)Math.Round(fraction * side);
            if (radius < 4)
                continue;
            for (var cy = radius; cy < h - radius; cy += 2)
            {
                var row = new List<(int X, double Score, double[] Profile)>();
                for (var cx = radius; cx < w - radius; cx += 2)
                {
                    if (Disc(luma, w, cx, cy, radius) is { } disc)
                        row.Add((cx, disc.Score, disc.Profile));
                }
                for (var a = 0; a < row.Count; a++)
                {
                    for (var b = a + 1; b < row.Count; b++)
                    {
                        if (row[b].X - row[a].X < 2 * radius)
                            continue;
                        var low = Math.Min(row[a].Score, row[b].Score);
                        if (low <= best)
                            continue;
                        var match = Correlation(row[a].Profile, row[b].Profile);
                        if (match >= 0.8 && low * match > best)
                            best = low * match;
                    }
                }
            }
        }
        return best;
    }

    /// <summary>A disc's concentric score and ring-mean profile; null when its rings barely differ (a flat or softly shaded area).</summary>
    private static (double Score, double[] Profile)? Disc(float[] luma, int w, int cx, int cy, int radius)
    {
        var profile = new double[radius];
        double ringSum = 0, ringSq = 0, angular = 0;
        for (var r = 1; r <= radius; r++)
        {
            var count = Math.Max(8, (int)Math.Round(2 * Math.PI * r));
            double sum = 0, sq = 0;
            for (var k = 0; k < count; k++)
            {
                var angle = 2 * Math.PI * k / count;
                var x = cx + (int)Math.Round(r * Math.Cos(angle));
                var y = cy + (int)Math.Round(r * Math.Sin(angle));
                double v = luma[y * w + x];
                sum += v;
                sq += v * v;
            }
            var mean = sum / count;
            profile[r - 1] = mean;
            angular += Math.Max(0, sq / count - mean * mean);
            ringSum += mean;
            ringSq += mean * mean;
        }
        var ringMean = ringSum / radius;
        var radial = Math.Max(0, ringSq / radius - ringMean * ringMean);
        angular /= radius;
        if (radial < MinRingSpread * MinRingSpread)
            return null;
        return (radial / (radial + angular), profile);
    }

    private static double Correlation(double[] a, double[] b)
    {
        double ma = a.Average(), mb = b.Average(), sab = 0, saa = 0, sbb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            sab += (a[i] - ma) * (b[i] - mb);
            saa += (a[i] - ma) * (a[i] - ma);
            sbb += (b[i] - mb) * (b[i] - mb);
        }
        return saa < 1e-12 || sbb < 1e-12 ? 0 : sab / Math.Sqrt(saa * sbb);
    }

    /// <summary>The luminance resampled to the signature size (box average), standardized.</summary>
    private static float[] BuildSignature(float[] luma, int w, int h)
    {
        const int s = SignatureSize;
        var sig = new float[s * s];
        for (var y = 0; y < s; y++)
        {
            int sy0 = y * h / s, sy1 = Math.Max(sy0 + 1, (y + 1) * h / s);
            for (var x = 0; x < s; x++)
            {
                int sx0 = x * w / s, sx1 = Math.Max(sx0 + 1, (x + 1) * w / s);
                double sum = 0;
                for (var yy = sy0; yy < sy1; yy++)
                {
                    for (var xx = sx0; xx < sx1; xx++)
                        sum += luma[yy * w + xx];
                }
                sig[y * s + x] = (float)(sum / ((sy1 - sy0) * (sx1 - sx0)));
            }
        }
        var mean = sig.Average();
        var spread = Math.Sqrt(sig.Sum(v => (v - mean) * (v - mean)) / sig.Length);
        for (var i = 0; i < sig.Length; i++)
            sig[i] = spread < 1e-6 ? 0f : (float)((sig[i] - mean) / spread);
        return sig;
    }
}

/// <summary>One image of a set as the classifier sees it: where it is, its name, and its layout when measured.</summary>
/// <param name="Source">The input as a job writes it (a path, or a package entry).</param>
/// <param name="Name">The file name without its extension.</param>
/// <param name="Stats">The layout statistics; null when the image wasn't read (names only).</param>
public sealed record SetImage(string Source, string Name, SetImageStats? Stats);

/// <summary>The class of one image and why.</summary>
public sealed record ClassifiedImage(SetImage Image, SetClass Class, string Reason);

/// <summary>
/// Classes every image of a texture set for the bulk set job (T11-13): by name first (the words of
/// <c>set-classes.json</c>, then the map and type words the converter's assignment uses), then by
/// layout for what the name leaves open (lip map, eye map, a variant of one of the set's maps).
/// Within each map, one plain diffuse image: the others become make-up variants.
/// </summary>
public static class SetClassifier
{
    /// <summary>How alike (signature correlation) an unnamed image must be to a plain map to count as its variant.</summary>
    public const double VariantSimilarity = 0.8;

    private static readonly Lazy<SetClassWords> DefaultWords = new(SetClassWords.LoadDefault);

    /// <summary>The route map a face-layout image (make-up, lips) belongs to: the map the word Face names.</summary>
    public static string FaceMap(TileTable route, SourceMapKeywords? keywords = null) =>
        (keywords ?? SourceMapKeywords.Default).MapOf(route.RouteId, ["Face"]) ?? route.MapNames[0];

    /// <summary>
    /// The newest class rules. 1: as first released (T11-13). 2 (T11-10): reflection images are skipped by
    /// name, an image too black to hold eye discs is no eye map, and several plain heads named for
    /// different characters are each a plain head (<see cref="SetCharacters"/>). A job records the rules
    /// its unclassed files are classed by (<c>classRules</c>, default 1), so an old job classes as it did.
    /// </summary>
    public const int LatestRules = 2;

    public static IReadOnlyList<ClassifiedImage> Classify(TileTable route, IReadOnlyList<SetImage> images, SourceMapKeywords? keywords = null, int rules = LatestRules)
    {
        keywords ??= SourceMapKeywords.Default;
        var words = DefaultWords.Value;
        var faceMap = FaceMap(route, keywords);
        var hasUdim = route.Udim.Count > 0 || route.IgnoredUdim.Count > 0;
        var result = new ClassifiedImage?[images.Count];
        var stated = new bool[images.Count];

        // 1. Names.
        for (var i = 0; i < images.Count; i++)
        {
            var image = images[i];
            var w = SourceMapKeywords.Words(image.Name);
            if (words.Skip(w, rules) is { } skip)
            {
                result[i] = new(image, SetClass.Skip, $"name ({skip.Word}): {skip.Reason}");
                continue;
            }
            var type = keywords.TypeOf(w, out var other);
            var map = hasUdim && SourceMapKeywords.UdimOf(w) is { } tile ? route.MapForUdim(tile) : keywords.MapOf(route.RouteId, w);
            if (words.Makeup(w) is { } makeup)
            {
                result[i] = type is null or MapType.Diffuse
                    ? new(image, new SetClass(SetKind.Makeup, map ?? faceMap), $"name ({makeup})")
                    : new(image, SetClass.Skip, $"name ({makeup}): a make-up {SkinMaps.Name(type.Value)} map isn't converted");
                continue;
            }
            if (words.Eyes(w) is { } eye)
            {
                // Eye maps convert diffuse only (T11-11): an eye bump or normal map is left out.
                result[i] = type is null or MapType.Diffuse
                    ? new(image, SetClass.Eyes, $"name ({eye})")
                    : new(image, SetClass.Skip, $"name ({eye}): an eye {SkinMaps.Name(type.Value)} map isn't converted (eye maps convert diffuse only)");
                continue;
            }
            if (words.Lips(w) is { } lip)
            {
                result[i] = type is null or MapType.Diffuse
                    ? new(image, new SetClass(SetKind.Lips, faceMap), $"name ({lip})")
                    : new(image, SetClass.Skip, $"name ({lip}): a lip {SkinMaps.Name(type.Value)} map isn't converted (lip detail maps are T11-15)");
                continue;
            }
            if (other)
            {
                result[i] = new(image, SetClass.Skip, "name: a map type the converter doesn't read");
                continue;
            }
            if (map is null)
                continue; // the layout decides below
            stated[i] = type is not null;
            result[i] = new(image, new SetClass(SetClass.KindOf(type ?? MapType.Diffuse), map), type is null ? "name, diffuse assumed" : "name");
        }

        // 2. Layout: a diffuse-looking image that is a lip map, and the images the name left open.
        for (var i = 0; i < images.Count; i++)
        {
            var stats = images[i].Stats;
            if (stats is null)
                continue;
            if (result[i] is { } named && (named.Class.Kind is SetKind.Makeup || (named.Class.Kind == SetKind.Diffuse && !stated[i]))
                && stats.LooksLikeLipMap && named.Class.Map == faceMap)
            {
                result[i] = named with { Class = new SetClass(SetKind.Lips, faceMap), Reason = named.Reason + "; layout: black except one small area (a lip map)" };
            }
        }
        for (var i = 0; i < images.Count; i++)
        {
            if (result[i] is not null)
                continue;
            var image = images[i];
            if (image.Stats is not { } stats)
            {
                result[i] = new(image, SetClass.Skip, "the name names no map of this route (the image wasn't read)");
                continue;
            }
            if (stats.LooksLikeLipMap)
            {
                result[i] = new(image, new SetClass(SetKind.Lips, faceMap), "layout: black except one small area (a lip map)");
                continue;
            }
            // A variant of one of the set's plain maps (a make-up face): the same layout as that map.
            var best = result.Select((r, k) => (r, k))
                .Where(p => p.r is { Class.Kind: SetKind.Diffuse } && images[p.k].Stats is not null)
                .Select(p => (p.r!, Score: stats.Similarity(images[p.k].Stats!)))
                .OrderByDescending(p => p.Score).ThenBy(p => p.Item1.Image.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (best.Item1 is { } like && best.Score >= VariantSimilarity)
            {
                result[i] = new(image, new SetClass(SetKind.Makeup, like.Class.Map),
                    Invariant($"layout: like the {like.Class.Map} map {like.Image.Name} (match {best.Score:0.00}), a variant"));
                continue;
            }
            // After the variants: make-up painted round both eyes is a pair of round shapes too.
            if (stats.LooksLikeEyeMap && (rules < 2 || stats.HasRoomForEyes))
            {
                result[i] = new(image, SetClass.Eyes, Invariant($"layout: a pair of round discs alike (an eye map, pair score {stats.EyePair:0.00})"));
                continue;
            }
            result[i] = new(image, SetClass.Skip, "the name names no map of this route, and the layout matches none of the set's maps");
        }

        // 3. One plain image per map and type: the shortest name (then the first); other diffuse
        // images become variants, other typed images are left out. A set with the heads of several
        // characters (T11-10) has one plain image per map, type and character.
        var heads = Enumerable.Range(0, images.Count).Where(i => result[i]!.Class == new SetClass(SetKind.Diffuse, faceMap)).ToList();
        var found = rules < 2 ? null : SetCharacters.Find(route, heads.Select(i => images[i].Name), result.Select(r => (r!.Image.Name, r.Class)), keywords);
        var characters = found is { IsSeveral: true } ? found : null;
        foreach (var group in Enumerable.Range(0, images.Count)
                     .Where(i => result[i]!.Class.Kind is SetKind.Diffuse or SetKind.Normal or SetKind.Bump or SetKind.Specular or SetKind.Gloss or SetKind.Roughness)
                     .GroupBy(i => (result[i]!.Class, Owner: characters?.OwnerOf(images[i].Name))))
        {
            var members = group.ToList();
            if (members.Count < 2)
                continue;
            // A head without a body is a variant of the head the body is named for, however short its name.
            var plain = members.OrderBy(i => found is { IsSeveral: false } && found.OwnerOf(images[i].Name) is null ? 1 : 0).ThenBy(i => stated[i] ? 0 : 1).ThenBy(i => images[i].Name.Length)
                .ThenBy(i => images[i].Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i).First();
            foreach (var i in members.Where(i => i != plain))
            {
                var c = result[i]!;
                result[i] = c.Class.Kind == SetKind.Diffuse
                    ? c with { Class = c.Class with { Kind = SetKind.Makeup }, Reason = $"{c.Reason}; {images[plain].Name} is the plain {c.Class.Map} image, so this is a variant" }
                    : c with { Class = SetClass.Skip, Reason = $"{c.Reason}; {images[plain].Name} is the {c.Class.Label} image" };
            }
        }
        if (characters is not null)
        {
            foreach (var i in heads.Where(i => result[i]!.Class.Kind == SetKind.Diffuse))
            {
                var c = result[i]!;
                result[i] = characters.OwnerOf(images[i].Name) is { } owner
                    ? c with { Reason = $"{c.Reason}; the plain head of {characters.All[owner].Label}, one of {characters.All.Count} characters in the set" }
                    : c with { Class = c.Class with { Kind = SetKind.Makeup }, Reason = $"{c.Reason}; no body in the set goes with this head, so it is a variant" };
            }
        }
        return result.Select(r => r!).ToList();
    }

    /// <summary>
    /// A name stem for a set from its plain images' names: the words they share at the start
    /// (<c>skin_FACE</c>, <c>skin_TORSO</c> give <c>skin</c>), cleaned for a file name; null when they share none.
    /// </summary>
    public static string? CommonName(IEnumerable<string> names)
    {
        var list = names.ToList();
        if (list.Count == 0)
            return null;
        var prefix = list.Aggregate((a, b) =>
        {
            var k = 0;
            while (k < a.Length && k < b.Length && char.ToLowerInvariant(a[k]) == char.ToLowerInvariant(b[k]))
                k++;
            return a[..k];
        });
        if (list.Count == 1)
        {
            var words = SourceMapKeywords.Words(prefix);
            prefix = words.Count > 1 ? prefix[..prefix.LastIndexOf(words[^1], StringComparison.Ordinal)] : prefix;
        }
        else
        {
            // Back to a word boundary in every name.
            while (prefix.Length > 0 && !list.All(n => n.Length == prefix.Length || Boundary(prefix[^1], n[prefix.Length])))
                prefix = prefix[..^1];
        }
        var clean = FileStem(prefix);
        return clean.Length == 0 ? null : clean;
    }

    /// <summary>True when a word ends between <paramref name="prev"/> and <paramref name="next"/> (as <see cref="SourceMapKeywords.Words"/> splits).</summary>
    private static bool Boundary(char prev, char next) =>
        !char.IsLetterOrDigit(prev) || !char.IsLetterOrDigit(next) || char.IsDigit(prev) != char.IsDigit(next) || (char.IsLower(prev) && char.IsUpper(next));

    /// <summary>A file name stem from any text: letters, digits, '-' and '_' kept, the rest '-', trimmed, at most 64 characters.</summary>
    public static string FileStem(string text)
    {
        var clean = new StringBuilder();
        foreach (var c in text)
        {
            var keep = char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '-';
            if (keep == '-' && (clean.Length == 0 || clean[^1] is '-' or '_'))
                continue;
            clean.Append(keep);
        }
        var stem = clean.ToString().Trim('-', '_');
        return stem.Length <= 64 ? stem : stem[..64].TrimEnd('-', '_');
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>The name words of <c>set-classes.json</c>.</summary>
    private sealed class SetClassWords
    {
        private readonly List<(List<string[]> Phrases, string Reason, int Since)> _skip = [];
        private readonly List<string[]> _eyes = [], _lips = [], _makeup = [];

        public (string Word, string Reason)? Skip(IReadOnlyList<string> words, int rules)
        {
            foreach (var (phrases, reason, since) in _skip)
            {
                if (since <= rules && Find(words, phrases) is { } word)
                    return (word, reason);
            }
            return null;
        }

        public string? Eyes(IReadOnlyList<string> words) => Find(words, _eyes);

        public string? Lips(IReadOnlyList<string> words) => Find(words, _lips);

        public string? Makeup(IReadOnlyList<string> words) => Find(words, _makeup);

        /// <summary>The first phrase found among the words (consecutive, case-insensitive), as the file spells it.</summary>
        private static string? Find(IReadOnlyList<string> words, List<string[]> phrases)
        {
            for (var i = 0; i < words.Count; i++)
            {
                foreach (var phrase in phrases)
                {
                    if (i + phrase.Length > words.Count)
                        continue;
                    var match = true;
                    for (var k = 0; k < phrase.Length && match; k++)
                        match = string.Equals(words[i + k], phrase[k], StringComparison.OrdinalIgnoreCase);
                    if (match)
                        return string.Join(" ", words.Skip(i).Take(phrase.Length));
                }
            }
            return null;
        }

        public static SetClassWords LoadDefault()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("set-classes.json", StringComparison.OrdinalIgnoreCase));
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            if (!root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1)
                throw new InvalidDataException("Unknown set classes schemaVersion.");
            var words = new SetClassWords();
            foreach (var s in root.GetProperty("skip").EnumerateArray())
                words._skip.Add((Phrases(s.GetProperty("words")), s.GetProperty("reason").GetString() ?? "", s.TryGetProperty("since", out var since) ? since.GetInt32() : 1));
            words._eyes.AddRange(Phrases(root.GetProperty("eyes")));
            words._lips.AddRange(Phrases(root.GetProperty("lips")));
            words._makeup.AddRange(Phrases(root.GetProperty("makeup")));
            return words;
        }

        private static List<string[]> Phrases(JsonElement array) =>
            array.EnumerateArray().Select(e => (e.GetString() ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 0).ToList();
    }
}
