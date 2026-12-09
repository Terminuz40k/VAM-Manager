namespace VarManager.Textures.Cleanup;

/// <summary>Where a blemish candidate was seen (docs/phase2/SPEC.md 8.3).</summary>
public static class BlemishSource
{
    public const string Diffuse = "diffuse";
    public const string Normal = "normal";
    public const string Both = "both";
}

/// <summary>
/// The diffuse and normal candidates of one tile, cross-referenced (docs/phase2/SPEC.md 8.3): a
/// diffuse and a normal candidate are the same blemish when their centres lie within
/// <see cref="NormalBlemishOptions.CrossRadiusPx"/> × s of each other or their footprints share a
/// texel. A diffuse candidate with a match is tagged <c>both</c>, one without <c>diffuse</c>; a
/// normal candidate that matches no diffuse candidate is tagged <c>normal</c>.
/// </summary>
public sealed class BlemishCrossReference
{
    /// <summary>For each diffuse candidate (in the detection's order), the normal candidates it matches (in theirs).</summary>
    public required IReadOnlyList<IReadOnlyList<NormalBlemishCandidate>> Matches { get; init; }

    /// <summary>The normal candidates that match no diffuse candidate, in the normal detection's order.</summary>
    public required IReadOnlyList<NormalBlemishCandidate> NormalOnly { get; init; }

    public required BlemishDetection Diffuse { get; init; }

    public required NormalBlemishDetection Normal { get; init; }

    /// <summary>The source tag of diffuse candidate number <paramref name="k"/> (0-based, detection order).</summary>
    public string SourceOf(int k) => Matches[k].Count > 0 ? BlemishSource.Both : BlemishSource.Diffuse;

    public int BothCount => Matches.Count(m => m.Count > 0);

    public static BlemishCrossReference Build(BlemishDetection diffuse, NormalBlemishDetection normal, float crossRadiusPx)
    {
        if (diffuse.Width != normal.Width || diffuse.Height != normal.Height)
            throw new ArgumentException($"The diffuse detection is {diffuse.Width}x{diffuse.Height}; the normal one is {normal.Width}x{normal.Height}.");
        var radius = crossRadiusPx * diffuse.Width / BlemishOptions.ReferenceResolution;
        var r2 = radius * radius;
        // Which normal candidate owns each texel (footprints don't overlap within one detection).
        var owner = new Dictionary<int, NormalBlemishCandidate>();
        foreach (var c in normal.Candidates)
        {
            foreach (var i in c.Texels)
                owner[i] = c;
        }
        var matched = new HashSet<NormalBlemishCandidate>();
        var matches = new List<IReadOnlyList<NormalBlemishCandidate>>();
        foreach (var d in diffuse.Candidates)
        {
            var found = new HashSet<NormalBlemishCandidate>();
            foreach (var c in normal.Candidates)
            {
                if ((c.X - d.X) * (c.X - d.X) + (c.Y - d.Y) * (c.Y - d.Y) <= r2)
                    found.Add(c);
            }
            foreach (var i in d.Texels)
            {
                if (owner.TryGetValue(i, out var c))
                    found.Add(c);
            }
            var list = found.OrderBy(c => c.Index).ToList();
            matched.UnionWith(list);
            matches.Add(list);
        }
        return new BlemishCrossReference
        {
            Matches = matches,
            NormalOnly = normal.Candidates.Where(c => !matched.Contains(c)).ToList(),
            Diffuse = diffuse,
            Normal = normal,
        };
    }
}
