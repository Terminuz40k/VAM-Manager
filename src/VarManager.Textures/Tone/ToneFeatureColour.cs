using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tone;

/// <summary>
/// The colour a feature should have on a given skin (T5-6): how much darker and how much more saturated than
/// the skin it lies in, and its hue. Relative on L and chroma, so it follows the toned skin; the hue is
/// absolute, but always at least <see cref="ToneFeatureColour.MinHueBelowSkin"/>° redder than the skin.
/// </summary>
/// <param name="Darker">Skin L minus the feature's L.</param>
/// <param name="MoreChroma">The feature's chroma minus the skin's.</param>
/// <param name="Hue">CIELAB hue in degrees (skin lies near 45 to 57, a pure pink near 0 to 10).</param>
public sealed record ToneFeatureTarget(double Darker, double MoreChroma, double Hue);

/// <summary>A choice of feature colours: one target for nipples and areolas, one for the genitals' mucosa.</summary>
public sealed record ToneFeatureStyle(ToneFeatureTarget Nipple, ToneFeatureTarget Mucosa)
{
    /// <summary>The <c>featureColour</c> values. <see cref="Skin"/> is off: features follow the skin's transform (and the feature keep).</summary>
    public const string Skin = "skin", Natural = "natural", Vibrant = "vibrant", Look = "look";

    public static readonly IReadOnlyList<string> Names = [Skin, Natural, Vibrant, Look];

    /// <summary>
    /// Living colours of a pale skin: the middle of three pale sets the user picked as right in VaM
    /// (nipples 9 to 21 darker than the skin, 9 to 17 more chroma, hue 33 to 39; mucosa L 45 to 67,
    /// chroma 25 to 53, hue 13 to 35). One mucosa colour for the inner islands and the opening, which
    /// meet on the mesh.
    /// </summary>
    public static readonly ToneFeatureStyle NaturalStyle = new(new(13, 13, 34), new(20, 14, 25));

    /// <summary>Pinker and stronger: the mucosa of the most vivid of the three sets, and nipples to go with it.</summary>
    public static readonly ToneFeatureStyle VibrantStyle = new(new(14, 18, 30), new(21, 25, 15));
}

/// <summary>What the feature colour step did to one feature area (for the report).</summary>
/// <param name="Area"><c>nipple</c> or <c>mucosa</c>.</param>
/// <param name="Texels">Texels with a weight above 0.5.</param>
/// <param name="Skin">The toned skin the target is relative to.</param>
/// <param name="Before">The median Lab of those texels before the step (after the tone match).</param>
/// <param name="After">The same after it.</param>
public sealed record ToneFeatureColourResult(string Area, long Texels, Lab Skin, Lab Before, Lab After);

/// <summary>
/// T5-6: moves nipples, areolas and the genitals' mucosa towards a target colour for the toned skin. The tone
/// match scales a feature's contrast with the skin's, so a tanned set's brown nipples come out grey on a pale
/// look, and giving the set's own contrast back isn't enough: pale skins have two to three times the chroma
/// excess, and a pinker hue.
/// <para>Each feature is found in the set's own map, before the tone match, inside an area worked out from the
/// figure (<see cref="NippleCentres"/>); its weight follows the feature's own edge, so its size, shape and
/// softness stay. Its typical colour (a median) is then moved to the target, and every texel moves by the same
/// Lab step times its weight: the texture survives and nothing is painted flat. A feature that is already more
/// saturated or pinker than the target keeps that, so a vivid set isn't overdriven.</para>
/// <para>The step acts only when the body becomes clearly lighter and pale (<see cref="Amount"/>).</para>
/// </summary>
public static class ToneFeatureColour
{
    /// <summary>A feature is always at least this many degrees of hue redder than the skin round it.</summary>
    public const double MinHueBelowSkin = 10;

    // How far from the target a feature may stay: up to this much darker or lighter, and redder or yellower.
    private const double DarkerSlack = 4, LighterSlack = 1, RedderSlack = 10, YellowerSlack = 1;

    /// <summary>The smoothing of the feature scores, and the reach of the mucosa's local colour, in texels at 4096.</summary>
    private const float ScoreSigma = 9, LocalSigma = 72;

    /// <summary>
    /// The score (Lab units, source map) a feature starts to count from, and the one it counts fully from. A
    /// faint one gets part of the step, so no small difference between two sets or two sides switches it on or off.
    /// </summary>
    private const double MinScore = 3, FullScore = 9;

    /// <summary>The most weight darkness alone gives, where <see cref="MucosaPlaces.Dark"/> is 1.</summary>
    private const double DarkShare = 0.75;

    /// <summary>What darkness counts against redness in the inner piece's folds (<see cref="MucosaPlaces.Dark"/> 2).</summary>
    private const double FoldShare = 1.6;

    /// <summary>The least range of darkness (L units past the first 8) that is taken as full.</summary>
    private const double LeastDark = 12;

    /// <summary>
    /// How much of the step applies: 0 up to 3 L of lightening, all from 10 L, and only on a resulting skin
    /// that is pale (from L 64, all from 76). A set toned a little, or toward a darker skin, keeps its features.
    /// The look's own colours (<paramref name="anySkin"/>) fit its skin whatever it is, so there only the
    /// size of the change counts.
    /// </summary>
    public static double Amount(Lab skinBefore, Lab skinAfter, bool anySkin = false) => anySkin
        ? Smooth(Math.Abs(skinAfter.L - skinBefore.L), 3, 10)
        : Smooth(skinAfter.L - skinBefore.L, 3, 10) * Smooth(skinAfter.L, 64, 76);

    /// <summary>
    /// The nipples' places on the torso tile as shares of its width and height, left one first: the centres
    /// of the two parts of the figure's areola region mask (made from the mesh at run time). Null when the
    /// mask doesn't have two parts side by side.
    /// </summary>
    public static (double X, double Y)[]? NippleCentres(float[] areola, int n)
    {
        var parts = Morphology.Label(areola, n, n);
        var two = Enumerable.Range(1, parts.Count).OrderByDescending(p => parts.Sizes[p]).ThenBy(p => p).Take(2).ToArray();
        if (two.Length < 2)
            return null;
        var centres = new (double X, double Y)[2];
        for (var k = 0; k < 2; k++)
        {
            double sx = 0, sy = 0;
            for (var i = 0; i < areola.Length; i++)
            {
                if (parts.Labels[i] != two[k])
                    continue;
                sx += i % n + 0.5;
                sy += i / n + 0.5;
            }
            centres[k] = (sx / parts.Sizes[two[k]] / n, sy / parts.Sizes[two[k]] / n);
        }
        Array.Sort(centres, (p, q) => p.X.CompareTo(q.X));
        double dx = centres[1].X - centres[0].X, dy = Math.Abs(centres[1].Y - centres[0].Y);
        return dx > 0.02 && dy < dx / 2 ? centres : null;
    }

    // ---- Nipples ----

    /// <summary>
    /// Moves the nipples and areolas of a toned torso (<paramref name="output"/>, in place) to
    /// <paramref name="target"/>. <paramref name="source"/> is the same tile before the tone match. Returns one
    /// entry per areola found; one that doesn't stand out from its skin is left alone.
    /// </summary>
    public static List<ToneFeatureColourResult> ApplyNipples(PlanarImage source, PlanarImage output, (double X, double Y)[] centres,
        ToneFeatureTarget target, double amount)
    {
        var results = new List<ToneFeatureColourResult>();
        if (!(amount > 0))
            return results;
        var sides = centres.Select(c => FindNipple(source, c, centres)).ToArray();
        // Both sides get the same share of the step, so one a little fainter than the other isn't treated otherwise.
        var presence = Presence(sides);
        foreach (var side in sides)
        {
            if (side is not { } found)
                continue;
            // A side with nothing on it is still left alone.
            var applied = amount * presence * Smooth(found.Level, 1, MinScore) * Smooth(found.Evidence, 0, 0.4);
            if (!(applied > 0))
                continue;
            var (area, weight, around) = (found.Area, found.Weight, found.Around);
            var after = Crop(output, area);
            var skin = Median(after, around);
            var feature = weight.Select(w => w > 0.5f).ToArray();
            var before = Median(after, feature);
            var goal = Goal(before, skin, target);
            // The match also flattened the areola's own contrasts (the nipple against the areola, its folds) with
            // the skin's: inside, they get the set's own size back. By the weight once more, so not at its edge.
            var own = Crop(source, area);
            var ownMedian = Median(own, feature);
            Write(output, area, after, weight, i => (
                applied * (goal.L - before.L + weight[i] * (own[0][i] - ownMedian.L - (after[0][i] - before.L))),
                applied * (goal.A - before.A + weight[i] * (own[1][i] - ownMedian.A - (after[1][i] - before.A))),
                applied * (goal.B - before.B + weight[i] * (own[2][i] - ownMedian.B - (after[2][i] - before.B)))));
            results.Add(new("nipple", feature.LongCount(f => f), skin, before, Median(Crop(output, area), feature)));
        }
        return results;
    }

    /// <summary>The nipples' colour on a map as a target (the look's own), the mean of both, or null when they don't stand out.</summary>
    public static ToneFeatureTarget? MeasureNipples(PlanarImage image, (double X, double Y)[] centres)
    {
        var found = new List<ToneFeatureTarget>();
        var sides = centres.Select(c => FindNipple(image, c, centres)).ToArray();
        if (Presence(sides) < 0.5)
            return null;
        foreach (var side in sides)
        {
            if (side is not { } f)
                continue;
            var lab = Crop(image, f.Area);
            found.Add(Relative(Median(lab, f.Weight.Select(w => w > 0.5f).ToArray()), Median(lab, f.Around)));
        }
        return found.Count == 0 || found.Any(t => t.MoreChroma < 4) ? null
            : new ToneFeatureTarget(found.Average(t => t.Darker), found.Average(t => t.MoreChroma), found.Average(t => t.Hue));
    }

    /// <param name="Level">The areola's own typical score.</param>
    /// <param name="Evidence">0 to 1: how sure it is that this is an areola and not a shadow.</param>
    private sealed record Nipple(Area Area, float[] Weight, bool[] Around, double Level, double Evidence);

    /// <summary>How clearly the two sides together show areolas, 0 to 1.</summary>
    private static double Presence(Nipple?[] sides) =>
        Smooth(sides.Average(s => s?.Level ?? 0), MinScore, FullScore) * sides.Max(s => s?.Evidence ?? 0);

    /// <summary>
    /// The areola round one centre: the texels darker or redder than the skin round it, in proportion to how
    /// far they are from that skin to the areola's own typical colour. First against a wide ring of skin, then
    /// against a ring just outside the areola found, so a tan line or the breast's shading doesn't count.
    /// <para>A soft shadow is darker too, but not redder, and not a round spot in the right place: without
    /// redness the shape has to say it is an areola (a greyed or very dark set's).</para>
    /// </summary>
    private static Nipple? FindNipple(PlanarImage source, (double X, double Y) centre, (double X, double Y)[] centres)
    {
        int n = source.Width;
        // The unit: half the distance between the nipples, about four times a usual areola's radius.
        var unit = (centres[1].X - centres[0].X) / 2 * n;
        double cx = centre.X * n, cy = centre.Y * n;
        var area = Area.Around(cx - 0.85 * unit, cy - 0.85 * unit, cx + 0.85 * unit, cy + 0.85 * unit, n);
        var lab = Crop(source, area);
        var distance = new double[area.Count];
        for (var i = 0; i < distance.Length; i++)
            distance[i] = Math.Sqrt(Square(area.X0 + i % area.W + 0.5 - cx) + Square(area.Y0 + i / area.W + 0.5 - cy));

        double inner = 0.5 * unit, outer = 0.7 * unit, radius = 0, level = 0;
        float[] score = [], red = [];
        bool[] around = [];
        for (var pass = 0; pass < 2; pass++)
        {
            around = distance.Select(d => d >= inner && d <= outer).ToArray();
            (score, red) = NippleScore(lab, Median(lab, around), area, ToneMasks.Scaled(ScoreSigma, n));
            var near = Where(score, i => distance[i] < 0.3 * unit);
            if (near.Length == 0)
                return null;
            var top = near[(int)(0.9 * (near.Length - 1))];
            if (top < 1)
                return null;
            // The level is the median over the areola itself, not its darkest part (the nipple).
            var body = Where(score, i => distance[i] < 0.48 * unit && score[i] > 0.4 * top);
            level = body[body.Length / 2];
            var count = 0;
            for (var i = 0; i < score.Length; i++)
            {
                if (distance[i] < 0.5 * unit && score[i] > 0.5 * level)
                    count++;
            }
            radius = Math.Max(Math.Sqrt(count / Math.PI), 0.06 * unit);
            inner = Math.Min(1.5 * radius, 0.6 * unit);
            outer = Math.Min(2.1 * radius, 0.8 * unit);
        }
        var reds = Where(red, i => distance[i] < 0.48 * unit && score[i] > 0.5 * level);
        var evidence = Math.Max(Smooth(reds[reds.Length / 2], 0.8, 2.5), Spot(score, distance, area, level, unit, cx, cy));

        // Past the areola's own edge the weight fades, so a shadow or a mole next to it isn't coloured.
        double from = Math.Min(1.25 * radius, 0.5 * unit), to = Math.Min(1.7 * radius, 0.7 * unit);
        var weight = new float[score.Length];
        for (var i = 0; i < weight.Length; i++)
            weight[i] = (float)(Smooth(score[i] / level, 0.15, 0.95) * (1 - Smooth(distance[i], from, to)));
        return new(area, weight, around, level, evidence);
    }

    /// <summary>0 to 1: whether the texels above half the level make one round spot of an areola's size, at the nipple's place, with an edge.</summary>
    private static double Spot(float[] score, double[] distance, Area area, double level, double unit, double cx, double cy)
    {
        double sx = 0, sy = 0;
        int count = 0, wide = 0, narrow = 0;
        bool In(int i, double share) => distance[i] < 0.7 * unit && score[i] > share * level;
        for (var i = 0; i < score.Length; i++)
        {
            if (In(i, 0.25))
                wide++;
            if (In(i, 0.75))
                narrow++;
            if (!In(i, 0.5))
                continue;
            count++;
            sx += area.X0 + i % area.W + 0.5;
            sy += area.Y0 + i / area.W + 0.5;
        }
        if (count == 0)
            return 0;
        (sx, sy) = (sx / count, sy / count);
        var radius = Math.Sqrt(count / Math.PI);
        var round = 0;
        for (var i = 0; i < score.Length; i++)
        {
            if (In(i, 0.5) && Square(area.X0 + i % area.W + 0.5 - sx) + Square(area.Y0 + i / area.W + 0.5 - sy) < Square(1.1 * radius))
                round++;
        }
        var away = Math.Sqrt(Square(sx - cx) + Square(sy - cy)) / unit;
        var soft = (Math.Sqrt(wide / Math.PI) - Math.Sqrt(narrow / Math.PI)) / radius;
        return Smooth((double)round / count, 0.8, 0.95) * (1 - Smooth(away, 0.1, 0.25)) * (1 - Smooth(radius / unit, 0.36, 0.48)) * (1 - Smooth(soft, 0.8, 1.2));
    }

    /// <summary>The score, darker plus redder than <paramref name="skin"/>, and its red part alone.</summary>
    private static (float[] Score, float[] Red) NippleScore(float[][] lab, Lab skin, Area area, float sigma)
    {
        var (sin, cos) = SkinDirection(skin);
        var score = new float[area.Count];
        var red = new float[area.Count];
        for (var i = 0; i < score.Length; i++)
        {
            red[i] = (float)Math.Max(0, lab[1][i] * sin - lab[2][i] * cos);
            score[i] = (float)Math.Max(0, skin.L - lab[0][i]) + red[i];
        }
        return (Gaussian.Blur(score, area.W, area.H, sigma), Gaussian.Blur(red, area.W, area.H, sigma));
    }

    // ---- Mucosa ----

    /// <summary>
    /// Where to look for mucosa, one weight per texel of the tile. <paramref name="Zone"/>: 0 nowhere.
    /// <paramref name="Dark"/>: how much a texel's being darker than the skin counts too (the folds of the inner
    /// piece, 2; the opening and the anus, up to 1; a tanned set's anus is brown, not red). <paramref name="Certain"/>: known
    /// to be mucosa (the inner islands), or null. <paramref name="Around"/>: which skin a texel is compared with,
    /// or null for the body's: 0 the body's, 1 the skin round the opening, 2 the skin round the anus, between
    /// them a blend. That skin is often redder or darker than the body's, and mustn't count as mucosa.
    /// </summary>
    public sealed record MucosaPlaces(float[] Zone, float[] Dark, float[]? Certain, float[]? Around = null);

    /// <summary>
    /// The places on a genitals tile without UV data, from the nipples' places on the torso tile, whose layout
    /// the genitals tile shares: the middle of the tile below the nipples, wide where the inner pieces lie (the
    /// belly of the torso layout) and narrow round the opening and the anus. Rough on purpose (in units of half
    /// the nipple distance, read off finished maps by eye): the colour decides inside it.
    /// </summary>
    public static MucosaPlaces PlacesFrom((double X, double Y)[] centres, int n)
    {
        double unit = (centres[1].X - centres[0].X) / 2, middle = (centres[0].X + centres[1].X) / 2, top = (centres[0].Y + centres[1].Y) / 2;
        var zone = new float[n * n];
        var dark = new float[n * n];
        var around = new float[n * n];
        Parallel.For(0, n, y =>
        {
            var down = ((y + 0.5) / n - top) / unit;
            var low = Smooth(down, 4.3, 4.9);
            var start = Smooth(down, 0.4, 0.7);
            for (var x = 0; x < n; x++)
            {
                var across = Math.Abs((x + 0.5) / n - middle) / unit;
                var wide = 1 - Smooth(across, 1.25, 1.6);
                var narrow = 1 - Smooth(across, 0.35, 0.6);
                var i = y * n + x;
                zone[i] = (float)(start * (wide + low * (narrow - wide)));
                // In the inner piece's folds darkness counts more: nothing else lies there.
                var folds = Smooth(down, 2.1, 2.4) * (1 - Smooth(down, 4, 4.3)) * (1 - Smooth(across, 0.5, 0.65));
                // Round the opening it counts half: hair and the shadows of the outer folds lie there.
                dark[i] = (float)(Smooth(down, 5, 5.4) * (1 - Smooth(across, 0.25, 0.45)) * (0.5 + 0.5 * Smooth(down, 6.1, 6.3)) + 2 * folds);
                around[i] = (float)(low + Smooth(down, 6.1, 6.3));
            }
        });
        return new(zone, dark, null, around);
    }

    /// <summary>
    /// Moves the mucosa of a toned genitals tile (<paramref name="output"/>, in place) to <paramref name="target"/>.
    /// <paramref name="skinBefore"/> and <paramref name="skinAfter"/> are the body's typical skin before and after
    /// the tone match; <paramref name="background"/> is the tile's flat background (above 0.5), never edited here.
    /// <paramref name="weight"/> is the weight per texel as applied, or null when nothing was found.
    /// </summary>
    public static ToneFeatureColourResult? ApplyMucosa(PlanarImage source, PlanarImage output, MucosaPlaces places, float[]? background,
        Lab skinBefore, Lab skinAfter, ToneFeatureTarget target, double amount, out float[]? weight)
    {
        weight = null;
        if (!(amount > 0) || FindMucosa(source, places, background, skinBefore) is not { } found)
            return null;
        var (area, w) = (found.Area, found.Weight);
        amount *= found.Presence;
        var after = Crop(output, area);
        var (result, step) = MoveMucosa(after, w, area, source.Width, skinAfter, target, amount);
        Write(output, area, after, w, step);
        weight = new float[source.PixelCount];
        for (var i = 0; i < w.Length; i++)
            weight[area.Index(i, source.Width)] = w[i];
        return result;
    }

    /// <summary>
    /// The same on a toned map that is still in Lab (three planes the size of the tile, moved in place): the
    /// genitals tile's donor, before it is pasted on the torso.
    /// </summary>
    public static ToneFeatureColourResult? ApplyMucosa(PlanarImage source, float[][] lab, MucosaPlaces places, float[]? background,
        Lab skinBefore, Lab skinAfter, ToneFeatureTarget target, double amount)
    {
        if (!(amount > 0) || FindMucosa(source, places, background, skinBefore) is not { } found)
            return null;
        var (area, w) = (found.Area, found.Weight);
        amount *= found.Presence;
        var n = source.Width;
        var after = new[] { new float[area.Count], new float[area.Count], new float[area.Count] };
        for (var i = 0; i < area.Count; i++)
        {
            for (var c = 0; c < 3; c++)
                after[c][i] = lab[c][area.Index(i, n)];
        }
        var (result, step) = MoveMucosa(after, w, area, n, skinAfter, target, amount);
        Parallel.For(0, area.H, y =>
        {
            for (int i = y * area.W, end = i + area.W; i < end; i++)
            {
                if (!(w[i] > 0))
                    continue;
                var (dl, da, db) = step(i);
                var at = area.Index(i, n);
                lab[0][at] = (float)(after[0][i] + w[i] * dl);
                lab[1][at] = (float)(after[1][i] + w[i] * da);
                lab[2][at] = (float)(after[2][i] + w[i] * db);
            }
        });
        return result;
    }

    /// <summary>The Lab step of each mucosa texel (before its weight), and what it does to the median colour.</summary>
    private static (ToneFeatureColourResult Result, Func<int, (double L, double A, double B)> Step) MoveMucosa(float[][] after, float[] w, Area area, int n,
        Lab skinAfter, ToneFeatureTarget target, double amount)
    {
        var feature = w.Select(v => v > 0.5f).ToArray();
        var median = Median(after, feature);
        // The colour each texel is moved from: half the feature's median, half its own neighbourhood's, so a
        // dull part is helped more than a vivid one, without losing the differences between them. In L a part
        // darker than the rest is moved from its own, so a lighter rest doesn't push it darker still.
        var sigma = ToneMasks.Scaled(LocalSigma, n);
        var local = MaskedGaussian.Blur(after, w, area.W, area.H, sigma, out var share);
        (double L, double A, double B) Step(int i)
        {
            var from = share[i] > 1e-4f
                ? new Lab(Math.Min(local[0][i], 0.5 * (median.L + local[0][i])), 0.5 * (median.A + local[1][i]), 0.5 * (median.B + local[2][i]))
                : median;
            var goal = Goal(from, skinAfter, target);
            return (amount * (goal.L - from.L), amount * (goal.A - from.A), amount * (goal.B - from.B));
        }
        var moved = new[] { new float[w.Length], new float[w.Length], new float[w.Length] };
        for (var i = 0; i < w.Length; i++)
        {
            if (!feature[i])
                continue;
            var (dl, da, db) = Step(i);
            moved[0][i] = (float)(after[0][i] + w[i] * dl);
            moved[1][i] = (float)(after[1][i] + w[i] * da);
            moved[2][i] = (float)(after[2][i] + w[i] * db);
        }
        return (new("mucosa", feature.LongCount(f => f), skinAfter, median, Median(moved, feature)), Step);
    }

    /// <summary>The mucosa's colour on a genitals map as a target (the look's own), or null when none stands out.</summary>
    public static ToneFeatureTarget? MeasureMucosa(PlanarImage image, MucosaPlaces places, float[]? background, Lab skin)
    {
        if (FindMucosa(image, places, background, skin) is not { } f)
            return null;
        if (f.Presence < 0.5)
            return null;
        var t = Relative(Median(Crop(image, f.Area), f.Weight.Select(w => w > 0.5f).ToArray()), skin);
        return t.MoreChroma < 4 ? null : t;
    }

    /// <summary>
    /// The mucosa: texels redder than the skin (their distance from the skin's hue line towards red, which
    /// shading and tan don't change), or, where <see cref="MucosaPlaces.Dark"/> allows, clearly darker; holes
    /// inside it belong to it. Gutter paint (a hue no skin has, or white) doesn't count.
    /// </summary>
    private static (Area Area, float[] Weight, double Presence)? FindMucosa(PlanarImage source, MucosaPlaces places, float[]? background, Lab skin)
    {
        var n = source.Width;
        if (Area.Of(places.Zone, n) is not { } area)
            return null;
        var lab = Crop(source, area);
        var sigma = ToneMasks.Scaled(ScoreSigma, n);
        var (sin, cos) = SkinDirection(skin);
        var skinHue = Hue(skin);

        var paint = new float[area.Count];
        var flat = new bool[area.Count];
        for (var i = 0; i < paint.Length; i++)
        {
            flat[i] = background is not null && background[area.Index(i, n)] > 0.5f;
            var x = new Lab(lab[0][i], lab[1][i], lab[2][i]);
            paint[i] = flat[i] || x.L > 96 || x.L < 3 || ToneSampler.WrapDegrees(Hue(x) - skinHue) is > 25 or < -100 ? 1f : 0f;
        }
        // Smoothed, so an odd texel inside the mucosa (noise in a dark fold) isn't left out on its own.
        var painted = Gaussian.Blur(paint, area.W, area.H, 0.6f * sigma);
        // The body's skin, and the skin round the opening and the anus: how red and how light each is.
        var skins = new (double Red, double L)[] { (0, skin.L), (0, skin.L), (0, skin.L) };
        double Red(int i) => lab[1][i] * sin - lab[2][i] * cos;
        if (places.Around is { } around)
        {
            for (var k = 1; k <= 2; k++)
            {
                bool Here(int i) => painted[i] < 0.1f && places.Zone[area.Index(i, n)] > 0.05f && Math.Abs(around[area.Index(i, n)] - k) < 0.01f;
                var reds = Where(Enumerable.Range(0, area.Count).Select(i => (float)Red(i)).ToArray(), Here);
                var lights = Where(lab[0], Here);
                if (reds.Length > 0)
                    // Not quite all of it, so soft mucosa that makes up much of this area still counts.
                    skins[k] = (0.8 * Math.Clamp(reds[reds.Length / 2], 0, 15), Math.Min(skin.L, lights[lights.Length / 2]));
            }
        }
        (double Red, double L) SkinAt(int i)
        {
            var at = places.Around is { } a ? a[area.Index(i, n)] : 0f;
            var k = Math.Min((int)at, 1);
            var (p, q, t) = (skins[k], skins[k + 1], at - k);
            return (p.Red + t * (q.Red - p.Red), p.L + t * (q.L - p.L));
        }
        var real = new float[area.Count];
        var red = new float[area.Count];
        var dark = new float[area.Count];
        for (var i = 0; i < real.Length; i++)
        {
            real[i] = flat[i] ? 0f : (float)(1 - Smooth(painted[i], 0.45, 0.65));
            var near = SkinAt(i);
            red[i] = (float)Math.Max(0, Red(i) - near.Red);
            // On a dark skin the same shade is fewer L units; counted as on a skin of L 70.
            dark[i] = (float)Math.Max(0, (near.L - lab[0][i]) * Math.Clamp(70 / near.L, 1, 1.6) - 8);
        }
        var smooth = MaskedGaussian.Blur([red, dark], real, area.W, area.H, sigma, out _);
        var inside = Where(smooth[0], i => real[i] > 0.5f && places.Zone[area.Index(i, n)] > 0.9f);
        if (inside.Length == 0)
            return null;
        // The mucosa's own level, held to a range: a very vivid part must not hide a milder one.
        var top = inside[(int)(0.95 * (inside.Length - 1))];
        var presence = Smooth(top, MinScore, FullScore);
        if (!(presence > 0))
            return null;
        var level = Math.Min(top, 16);

        // What is only dark, not red, counts by how dark it is within its own place, up to a part: the colour then
        // follows the creases and the soft edge of a brown anus instead of filling it evenly.
        var range = new double[3];
        for (var k = 0; k <= 2; k++)
        {
            var darks = Where(smooth[1], i =>
            {
                var at = area.Index(i, n);
                return real[i] > 0.5f && places.Dark[at] is > 0.3f and <= 1f && !(places.Certain?[at] > 0)
                    && Math.Abs((places.Around?[at] ?? 0) - k) < 0.01;
            });
            range[k] = Math.Max(LeastDark, darks.Length == 0 ? 0 : darks[(int)(0.97 * (darks.Length - 1))]);
        }
        double RangeAt(int at)
        {
            var a = places.Around?[at] ?? 0f;
            var k = Math.Min((int)a, 1);
            return range[k] + (a - k) * (range[k + 1] - range[k]);
        }

        // A finer look at the edge only: the inner pieces are cut out sharply in most maps, and the smoothed
        // score alone would tint the skin next to them and leave a pale rim inside.
        var fine = MaskedGaussian.Blur([red, dark], real, area.W, area.H, 0.2f * sigma, out _);
        var weight = new float[area.Count];
        var shade = new float[area.Count];
        var beside = Gaussian.Blur(paint, area.W, area.H, 1.5f * sigma);
        for (var i = 0; i < weight.Length; i++)
        {
            var at = area.Index(i, n);
            var folds = Math.Max(0, places.Dark[at] - 1);
            double Of(float[][] s) => Smooth((s[0][i] + FoldShare * s[1][i] * folds) / level, 0.28, 0.68);
            var v = Of(smooth);
            var edge = 4 * v * (1 - v); // 1 half way up the ramp, 0 inside and outside
            weight[i] = (float)((v + edge * (Of(fine) - v)) * places.Zone[at]) * real[i];
            if (places.Certain is { } certain)
                weight[i] = Math.Max(weight[i], certain[at] * real[i]);
            // In proportion, with no plateau, and not beside gutter paint, whose blend with the skin is dark too.
            var deep = Math.Clamp(0.5 * (smooth[1][i] + fine[1][i]) / RangeAt(at), 0, 1);
            shade[i] = (float)(DarkShare * deep * (1 - Smooth(beside[i], 0.01, 0.1)) * Math.Min(1, places.Dark[at]) * places.Zone[at]) * real[i];
        }
        DropSpecks(weight, area, n);
        DropSpecks(shade, area, n, 0.2f);
        for (var i = 0; i < weight.Length; i++)
            weight[i] = 1 - (1 - weight[i]) * (1 - shade[i]);
        CloseHoles(weight, real, area, sigma, n);
        // A hole can lie outside the places (a gap the donor isn't pasted into), where there is nothing to move.
        for (var i = 0; i < weight.Length; i++)
            weight[i] = Math.Min(weight[i], places.Zone[area.Index(i, n)]);
        return weight.Any(w => w > 0.5f) ? (area, weight, presence) : null;
    }

    /// <summary>
    /// Leaves out what isn't part of a real piece of mucosa: a ruddy or dark speck on the skin near it (up to
    /// 1,200 texels at 4096, about half a small anus), and a faint tint far from any piece.
    /// </summary>
    private static void DropSpecks(float[] weight, Area area, int n, float threshold = 0.5f)
    {
        var parts = Morphology.Label(weight, area.W, area.H, threshold);
        var least = 1200.0 * n / 4096 * n / 4096;
        var pieces = DistanceTransform.Compute(parts.Labels.Select(l => l > 0).ToArray(), area.W, area.H);
        var large = DistanceTransform.Compute(parts.Labels.Select(l => l > 0 && parts.Sizes[l] > least).ToArray(), area.W, area.H);
        double from = ToneMasks.Scaled(40, n), to = ToneMasks.Scaled(110, n);
        for (var i = 0; i < weight.Length; i++)
        {
            if (!(weight[i] > 0))
                continue;
            var speck = pieces.Nearest[i] is >= 0 and var at && parts.Sizes[parts.Labels[at]] <= least;
            weight[i] = speck ? 0 : (float)(weight[i] * (1 - Smooth(large.Distance[i], from, to)));
        }
    }

    /// <summary>Gives small holes inside the mucosa (a paler fold, the opening's middle) its weight.</summary>
    private static void CloseHoles(float[] weight, float[] real, Area area, float sigma, int n)
    {
        var filled = Morphology.FillHoles(weight, area.W, area.H);
        var holes = new float[weight.Length];
        for (var i = 0; i < holes.Length; i++)
            holes[i] = weight[i] <= 0.5f && filled[i] > 0.5f ? 1f : 0f;
        var parts = Morphology.Label(holes, area.W, area.H);
        if (parts.Count == 0)
            return;
        var largest = 10_000.0 * n / 4096 * n / 4096;
        var solid = new float[weight.Length];
        for (var i = 0; i < solid.Length; i++)
            solid[i] = weight[i] > 0.5f || parts.Labels[i] > 0 && parts.Sizes[parts.Labels[i]] <= largest ? 1f : 0f;
        var soft = Gaussian.Blur(solid, area.W, area.H, sigma);
        for (var i = 0; i < weight.Length; i++)
            weight[i] = Math.Max(weight[i], (float)Smooth(soft[i], 0.5, 1) * real[i]);
    }

    /// <summary>
    /// Continues the mucosa into a genitals tile's flat background (texture rule 4), so the mesh doesn't
    /// sample the background along the inner pieces' edges: the background texels within the padding width of
    /// a piece, next to mucosa only. The piece's outermost two texels at 4096, half background in most maps,
    /// are rebuilt with it.
    /// </summary>
    public static void PadMucosa(PlanarImage output, float[] weight, float[] background)
    {
        int w = output.Width, h = output.Height;
        var distance = DistanceTransform.Compute(background.Select(b => b > 0.5f).ToArray(), w, h).Distance;
        var edge = ToneMasks.Scaled(2, w);
        var island = new int[w * h];
        var mucosa = new bool[w * h];
        var any = false;
        for (var i = 0; i < island.Length; i++)
        {
            island[i] = distance[i] > edge ? 0 : -1;
            mucosa[i] = weight[i] > 0.5f && island[i] == 0;
            any |= mucosa[i];
        }
        if (!any)
            return;
        var radius = EdgePadding.RadiusFor(w) + (int)Math.Ceiling(edge);
        var near = DistanceTransform.Compute(mucosa, w, h).Distance;
        var plan = EdgePadding.Plan(island, w, h, radius);
        for (var c = 0; c < 3; c++)
        {
            var plane = output[c];
            var padded = (float[])plane.Clone();
            plan.Fill(padded);
            for (var i = 0; i < plane.Length; i++)
            {
                if (island[i] < 0 && near[i] <= radius)
                    plane[i] = padded[i];
            }
        }
    }

    // ---- Shared ----

    /// <summary>
    /// The colour a feature whose typical colour is <paramref name="feature"/> should have: the target's on
    /// this skin, or its own value where that already lies close to the target, is more saturated or (within
    /// limits) pinker.
    /// </summary>
    internal static Lab Goal(Lab feature, Lab skin, ToneFeatureTarget target)
    {
        double l = skin.L - target.Darker, c = Chroma(skin) + target.MoreChroma, h = Math.Min(target.Hue, Hue(skin) - MinHueBelowSkin);
        var hue = h + Math.Clamp(ToneSampler.WrapDegrees(Hue(feature) - h), -RedderSlack, YellowerSlack);
        var chroma = Math.Max(Chroma(feature), c);
        var radians = hue * Math.PI / 180;
        return new Lab(Math.Clamp(feature.L, l - DarkerSlack, l + LighterSlack), chroma * Math.Cos(radians), chroma * Math.Sin(radians));
    }

    private static ToneFeatureTarget Relative(Lab feature, Lab skin) => new(skin.L - feature.L, Chroma(feature) - Chroma(skin), Hue(feature));

    private static (double Sin, double Cos) SkinDirection(Lab skin)
    {
        var c = Math.Max(1e-6, Chroma(skin));
        return (skin.B / c, skin.A / c);
    }

    private static double Chroma(Lab x) => Math.Sqrt(x.A * x.A + x.B * x.B);

    private static double Hue(Lab x) => Math.Atan2(x.B, x.A) * 180 / Math.PI;

    private static double Square(double v) => v * v;

    private static double Smooth(double v, double from, double to)
    {
        var t = Math.Clamp((v - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>A rectangle of a square tile, indexed row by row.</summary>
    private sealed record Area(int X0, int Y0, int W, int H)
    {
        public int Count => W * H;

        public int Index(int i, int n) => (Y0 + i / W) * n + X0 + i % W;

        public static Area Around(double x0, double y0, double x1, double y1, int n)
        {
            int ax = Math.Clamp((int)Math.Floor(x0), 0, n - 1), ay = Math.Clamp((int)Math.Floor(y0), 0, n - 1);
            int bx = Math.Clamp((int)Math.Ceiling(x1), ax + 1, n), by = Math.Clamp((int)Math.Ceiling(y1), ay + 1, n);
            return new(ax, ay, bx - ax, by - ay);
        }

        /// <summary>The bounds of the texels above 0, or null when there are none.</summary>
        public static Area? Of(float[] plane, int n)
        {
            int x0 = n, y0 = n, x1 = -1, y1 = -1;
            for (var i = 0; i < plane.Length; i++)
            {
                if (!(plane[i] > 0))
                    continue;
                x0 = Math.Min(x0, i % n);
                x1 = Math.Max(x1, i % n);
                y0 = Math.Min(y0, i / n);
                y1 = i / n;
            }
            return x1 < 0 ? null : new(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        }
    }

    /// <summary>The Lab planes of a rectangle of an sRGB image.</summary>
    private static float[][] Crop(PlanarImage srgb, Area area)
    {
        var lab = new[] { new float[area.Count], new float[area.Count], new float[area.Count] };
        Parallel.For(0, area.H, y =>
        {
            for (int i = y * area.W, end = i + area.W, at = area.Index(i, srgb.Width); i < end; i++, at++)
            {
                var x = ColorSpace.SrgbToLab(srgb[0][at], srgb[1][at], srgb[2][at]);
                lab[0][i] = (float)x.L;
                lab[1][i] = (float)x.A;
                lab[2][i] = (float)x.B;
            }
        });
        return lab;
    }

    /// <summary>Adds weight × step to the texels with a weight; the others keep their value exactly.</summary>
    private static void Write(PlanarImage output, Area area, float[][] lab, float[] weight, Func<int, (double L, double A, double B)> step)
    {
        Parallel.For(0, area.H, y =>
        {
            for (int i = y * area.W, end = i + area.W, at = area.Index(i, output.Width); i < end; i++, at++)
            {
                double w = weight[i];
                if (!(w > 0))
                    continue;
                var (dl, da, db) = step(i);
                var (r, g, b) = ColorSpace.LabToSrgb(new Lab(lab[0][i] + w * dl, lab[1][i] + w * da, lab[2][i] + w * db));
                output[0][at] = (float)Math.Clamp(r, 0, 1);
                output[1][at] = (float)Math.Clamp(g, 0, 1);
                output[2][at] = (float)Math.Clamp(b, 0, 1);
            }
        });
    }

    /// <summary>The values where <paramref name="where"/> holds, sorted.</summary>
    private static float[] Where(float[] plane, Func<int, bool> where)
    {
        var values = new List<float>();
        for (var i = 0; i < plane.Length; i++)
        {
            if (where(i))
                values.Add(plane[i]);
        }
        values.Sort();
        return [.. values];
    }

    private static Lab Median(float[][] lab, bool[] where)
    {
        double Of(float[] plane) => Where(plane, i => where[i]) is { Length: > 0 } v ? v[v.Length / 2] : 0;
        return new Lab(Of(lab[0]), Of(lab[1]), Of(lab[2]));
    }
}
