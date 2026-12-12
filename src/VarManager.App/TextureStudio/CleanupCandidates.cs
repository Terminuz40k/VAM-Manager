using System.IO;
using System.Text.Json;
using System.Windows.Media;
using VarManager.App.Mvvm;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio;

/// <summary>What found a spot, for its outline colour: the diffuse, the normal map, both, or the hair detection.</summary>
public static class CandidateKinds
{
    public const string Diffuse = "diffuse";
    public const string Normal = "normal";
    public const string Both = "both";
    public const string Hair = "hair";
}

/// <summary>The outline colours by kind (the tile view, the list's dots and the legend), and grey for a spot that stays.</summary>
public static class CandidateColors
{
    public static readonly Color Diffuse = Color.FromRgb(0xFF, 0xC4, 0x00);
    public static readonly Color Normal = Color.FromRgb(0x2E, 0xB8, 0xFF);
    public static readonly Color Both = Color.FromRgb(0xFF, 0x4F, 0xD8);
    public static readonly Color Hair = Color.FromRgb(0xA0, 0x78, 0xFF);
    public static readonly Color Off = Color.FromRgb(0x9A, 0x9A, 0x9A);

    public static Brush DiffuseBrush { get; } = Frozen(Diffuse);
    public static Brush NormalBrush { get; } = Frozen(Normal);
    public static Brush BothBrush { get; } = Frozen(Both);
    public static Brush HairBrush { get; } = Frozen(Hair);
    public static Brush OffBrush { get; } = Frozen(Off);

    public static Color For(string kind) => kind switch
    {
        CandidateKinds.Normal => Normal,
        CandidateKinds.Both => Both,
        CandidateKinds.Hair => Hair,
        _ => Diffuse,
    };

    public static Brush BrushFor(string kind) => kind switch
    {
        CandidateKinds.Normal => NormalBrush,
        CandidateKinds.Both => BothBrush,
        CandidateKinds.Hair => HairBrush,
        _ => DiffuseBrush,
    };

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// One spot the clean job found in a detect-only run (T9-2): its id, what found it, where it is on the
/// tile (texels of the tile at <see cref="CleanupCandidateList.Resolution"/>), and whether it will be
/// cleaned. Unticking it adds its id to the job's <c>disable</c>: the job then keeps its texels
/// bit-identical on every map.
/// </summary>
public sealed class CleanupCandidate : ObservableObject
{
    private bool _isEnabled = true;

    public CleanupCandidate(string id, string task, string source, double x, double y, double radius, (int X, int Y, int Width, int Height) box, double score, int area,
        string? channel = null, string? relief = null)
    {
        Id = id;
        Task = task;
        Source = source;
        X = x;
        Y = y;
        Radius = radius;
        Box = box;
        Score = score;
        Area = area;
        Channel = channel;
        Relief = relief;
    }

    public string Id { get; }

    /// <summary>What the list calls the spot: "Spot 1", "Bump 2", "Hair area 3" (U3-3). The stored id stays; it is in the tooltip.</summary>
    public string Name
    {
        get
        {
            var end = Id.Length;
            var start = end;
            while (start > 0 && char.IsAsciiDigit(Id[start - 1]))
                start--;
            if (start == end || !int.TryParse(Id.AsSpan(start), out var number))
                return Id;
            return $"{(Kind == CandidateKinds.Hair ? "Hair area" : Kind == CandidateKinds.Normal ? "Bump" : "Spot")} {number}";
        }
    }

    /// <summary>"blemish" or "hair".</summary>
    public string Task { get; }

    /// <summary>"diffuse", "normal" or "both".</summary>
    public string Source { get; }

    /// <summary>The colour key: <see cref="CandidateKinds"/>.</summary>
    public string Kind => Task == "hair" ? CandidateKinds.Hair : Source switch
    {
        CandidateKinds.Normal => CandidateKinds.Normal,
        CandidateKinds.Both => CandidateKinds.Both,
        _ => CandidateKinds.Diffuse,
    };

    /// <summary>The kind's colour, for the list's dot.</summary>
    public Brush KindBrush => CandidateColors.BrushFor(Kind);

    /// <summary>The centre, in texels (row 0 at the top).</summary>
    public double X { get; }

    public double Y { get; }

    /// <summary>The footprint's radius in texels.</summary>
    public double Radius { get; }

    public (int X, int Y, int Width, int Height) Box { get; }

    public double Score { get; }

    public int Area { get; }

    public string? Channel { get; }

    public string? Relief { get; }

    /// <summary>What the list shows after the id: "Blemish, diffuse and normal map", "Hair".</summary>
    public string What => Kind switch
    {
        CandidateKinds.Hair => "Hair",
        CandidateKinds.Normal => Relief is { } r ? $"Bump, normal map ({r})" : "Bump, normal map",
        CandidateKinds.Both => "Spot, diffuse and normal map",
        _ => "Spot, diffuse",
    };

    /// <summary>The list's second line: size and score.</summary>
    public string Detail => $"{Area} px, score {Score:0.0}";

    /// <summary>True: the spot is cleaned. False: it stays exactly as it is (the job's <c>disable</c>).</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (!SetProperty(ref _isEnabled, value))
                return;
            // Ticked again: it is a change again, so it is listed and drawn again (T7-7).
            if (value)
                Restore();
            Toggled?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool _isShown = true;
    private bool _isRemoved;

    /// <summary>T7-7: whether the tile view draws its outline (the details pane's show/hide); a hidden spot is still cleaned when ticked.</summary>
    public bool IsShown
    {
        get => _isShown;
        set => SetProperty(ref _isShown, value);
    }

    /// <summary>
    /// T7-7: removed in the details pane: switched off (stays as it is), its outline hidden, and left out
    /// of the details pane's list of changes. Ticking it again (in the tab's list) brings it back.
    /// </summary>
    public bool IsRemoved
    {
        get => _isRemoved;
        private set => SetProperty(ref _isRemoved, value);
    }

    /// <summary>Removes the spot from the changes (T7-7): switched off and hidden.</summary>
    internal void Remove()
    {
        IsShown = false;
        IsRemoved = true;
        IsEnabled = false;
    }

    /// <summary>Marks the spot removed without telling the tab (stored choices being loaded).</summary>
    internal void LoadRemoved()
    {
        Load(false);
        IsShown = false;
        IsRemoved = true;
    }

    private void Restore()
    {
        IsRemoved = false;
        IsShown = true;
    }

    /// <summary>Sets <see cref="IsEnabled"/> without telling the tab (when the tab itself loads the choices).</summary>
    internal void Load(bool enabled)
    {
        if (enabled)
            Restore();
        if (_isEnabled == enabled)
            return;
        _isEnabled = enabled;
        OnPropertyChanged(nameof(IsEnabled));
    }

    internal event EventHandler? Toggled;
}

/// <summary>A detect-only run's candidate list (<c>&lt;tile&gt;_clean_candidates.json</c>, SPEC 8.6).</summary>
public sealed class CleanupCandidateList
{
    public CleanupCandidateList(string path, string tile, int resolution, IReadOnlyList<CleanupCandidate> candidates)
    {
        Path = path;
        Tile = tile;
        Resolution = resolution;
        Candidates = candidates;
    }

    /// <summary>The file it was read from; its name carries a content hash.</summary>
    public string Path { get; }

    public string Tile { get; }

    /// <summary>The tile's size in texels: the candidates' coordinates are in these.</summary>
    public int Resolution { get; }

    public IReadOnlyList<CleanupCandidate> Candidates { get; }

    /// <summary>Reads a candidate list; throws <see cref="InvalidDataException"/> naming the file when it can't be read.</summary>
    public static CleanupCandidateList Load(string path)
    {
        try
        {
            return Parse(path, File.ReadAllText(path));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new InvalidDataException($"The spot list {path} can't be read: {e.Message}", e);
        }
    }

    public static CleanupCandidateList Parse(string path, string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        var tile = root.TryGetProperty("tile", out var t) ? t.GetString() ?? "" : "";
        var resolution = root.GetProperty("resolution").GetInt32();
        var list = new List<CleanupCandidate>();
        if (root.TryGetProperty("candidates", out var candidates))
        {
            foreach (var c in candidates.EnumerateArray())
            {
                var box = c.GetProperty("box");
                list.Add(new CleanupCandidate(
                    c.GetProperty("id").GetString()!,
                    Text(c, "task") ?? "blemish",
                    Text(c, "source") ?? CandidateKinds.Diffuse,
                    c.GetProperty("x").GetDouble(),
                    c.GetProperty("y").GetDouble(),
                    c.TryGetProperty("radiusPx", out var r) ? r.GetDouble() : 0,
                    (box.GetProperty("x").GetInt32(), box.GetProperty("y").GetInt32(), box.GetProperty("width").GetInt32(), box.GetProperty("height").GetInt32()),
                    c.TryGetProperty("score", out var s) ? s.GetDouble() : 0,
                    c.TryGetProperty("areaPx", out var a) ? a.GetInt32() : 0,
                    Text(c, "channel"),
                    Text(c, "relief")));
            }
        }
        return new CleanupCandidateList(path, tile, resolution, list);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The smallest outline a spot gets on the tile, in texels: a 3 px mole is still something to click.</summary>
    public const double MinOutlineRadius = 6;

    /// <summary>The outline's radius on the tile: the footprint's radius plus a margin, at least <see cref="MinOutlineRadius"/>.</summary>
    public static double OutlineRadius(CleanupCandidate candidate) => Math.Max(MinOutlineRadius, candidate.Radius * 1.4 + 2);

    /// <summary>
    /// The spot a click at (x, y) is on, in continuous texel coordinates (texel (0, 0) covers 0 to 1): the
    /// one whose outline holds the point (the circle round the texel centre, or the box for a hair region),
    /// the smallest first, so a mole inside a larger region can still be picked. <paramref name="slack"/>
    /// widens every outline (texels), for a click a little off; <paramref name="minRadius"/> is the
    /// smallest circle (texels), as the view draws it. Null when none is.
    /// </summary>
    public static CleanupCandidate? HitTest(IEnumerable<CleanupCandidate> candidates, double x, double y, double slack = 0, double minRadius = 0)
    {
        CleanupCandidate? best = null;
        var bestSize = double.MaxValue;
        foreach (var c in candidates)
        {
            double size;
            if (c.Kind == CandidateKinds.Hair)
            {
                var b = c.Box;
                if (x < b.X - slack || y < b.Y - slack || x > b.X + b.Width + slack || y > b.Y + b.Height + slack)
                    continue;
                size = (double)b.Width * b.Height;
            }
            else
            {
                var r = Math.Max(minRadius, OutlineRadius(c)) + slack;
                var dx = x - (c.X + 0.5);
                var dy = y - (c.Y + 0.5);
                if (dx * dx + dy * dy > r * r)
                    continue;
                size = r * r * Math.PI;
            }
            if (size < bestSize)
            {
                best = c;
                bestSize = size;
            }
        }
        return best;
    }

    /// <summary>A switched-off spot as stored: its id now and where it is.</summary>
    public CleanupSpot SpotOf(CleanupCandidate c) =>
        new() { Id = c.Id, X = c.X, Y = c.Y, Radius = c.Radius, Resolution = Resolution };

    /// <summary>
    /// Matches stored switched-off spots to this list's candidates by place, not by id (ids are
    /// positions in a list, and another detection run can number the same spots differently): each
    /// stored spot goes to the nearest candidate whose centre is within its radius (at least 2 texels,
    /// scaled to this list's resolution), nearest pairs first, one spot per candidate. A spot stored
    /// without a resolution (ids only) is matched by id. Returns the matches and the spots left over.
    /// </summary>
    public (Dictionary<CleanupSpot, CleanupCandidate> Matched, List<CleanupSpot> Unmatched) Match(IReadOnlyList<CleanupSpot> spots)
    {
        var matched = new Dictionary<CleanupSpot, CleanupCandidate>(ReferenceEqualityComparer.Instance);
        var taken = new HashSet<CleanupCandidate>(ReferenceEqualityComparer.Instance);
        var pairs = new List<(double Distance, int Spot, int Candidate)>();
        for (var i = 0; i < spots.Count; i++)
        {
            var spot = spots[i];
            if (spot.Resolution <= 0)
            {
                var byId = Candidates.FirstOrDefault(c => string.Equals(c.Id, spot.Id, StringComparison.OrdinalIgnoreCase));
                if (byId is not null && taken.Add(byId))
                    matched[spot] = byId;
                continue;
            }
            var scale = (double)Resolution / spot.Resolution;
            var reach = Math.Max(2, spot.Radius) * scale;
            for (var k = 0; k < Candidates.Count; k++)
            {
                var c = Candidates[k];
                var dx = c.X - spot.X * scale;
                var dy = c.Y - spot.Y * scale;
                var d = Math.Sqrt(dx * dx + dy * dy);
                if (d <= reach)
                    pairs.Add((d, i, k));
            }
        }
        foreach (var (_, i, k) in pairs.OrderBy(p => p.Distance).ThenBy(p => p.Spot).ThenBy(p => p.Candidate))
        {
            if (matched.ContainsKey(spots[i]) || !taken.Add(Candidates[k]))
                continue;
            matched[spots[i]] = Candidates[k];
        }
        return (matched, spots.Where(s => !matched.ContainsKey(s)).ToList());
    }
}
