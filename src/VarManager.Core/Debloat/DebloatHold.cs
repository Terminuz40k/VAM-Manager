using VarManager.Core.Index;
using VarManager.Core.Pending;
using VarManager.Core.Shared;

namespace VarManager.Core.Debloat;

/// <summary>
/// What may be sent to de-bloat now, given the de-bloats already in the queue (D12-4, D18-2). Two
/// de-bloats must never undo each other: a package a queued de-bloat points at (a reference or an
/// added dependency) is held back, because de-bloating it could remove what the queued one relies on;
/// and the package a queued de-bloat is about to change, or one sent now, is never pointed at. Used by
/// every path that stages de-bloat: Looks, Library and Duplicate morphs.
/// </summary>
public sealed class DebloatHold
{
    private DebloatHold(IReadOnlyList<IndexRecord> send, IReadOnlyList<IndexRecord> held, Func<IndexRecord, bool> canBeTarget)
    {
        Send = send;
        Held = held;
        CanBeTarget = canBeTarget;
    }

    /// <summary>The packages to plan de-bloat for.</summary>
    public IReadOnlyList<IndexRecord> Send { get; }

    /// <summary>Packages left out because a queued de-bloat points at them.</summary>
    public IReadOnlyList<IndexRecord> Held { get; }

    /// <summary>Which packages the new plans may point at: <c>canBeTarget</c>, and neither sent now nor a queued de-bloat's source.</summary>
    public Func<IndexRecord, bool> CanBeTarget { get; }

    /// <param name="records">The packages the user sends to de-bloat.</param>
    /// <param name="queued">The pending queue's entries; only de-bloat entries count.</param>
    /// <param name="canBeTarget">The feature's own rule for targets, for example "not a look".</param>
    public static DebloatHold For(IReadOnlyList<IndexRecord> records, IEnumerable<PendingEntry> queued, Func<IndexRecord, bool> canBeTarget)
    {
        var steps = queued.Where(e => e.Action == DebloatPlanner.Action).SelectMany(e => e.Steps).ToList();
        var targets = steps.Where(s => s.Repack is not null).SelectMany(s => Targets(s.Repack!)).ToList();

        var held = records.Where(r => r.Name is { } name && targets.Any(t => t.IsSatisfiedBy(name))).ToList();
        var send = records.Except(held).ToList();

        var changing = send.Select(r => Full(r.Path))
            .Concat(steps.Select(s => Full(s.Source)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new DebloatHold(send, held, target => !changing.Contains(Full(target.Path)) && canBeTarget(target));
    }

    /// <summary>"· 1 held back: a de-bloat already in the queue points at it", or "" when none.</summary>
    public string Notice() => Held.Count switch
    {
        0 => "",
        1 => $" · {Held[0].FullName ?? Path.GetFileName(Held[0].Path)} held back: a de-bloat already in the queue points at it",
        _ => $" · {Held.Count:N0} packages held back: de-bloats already in the queue point at them",
    };

    /// <summary>The packages a queued repack points at: what it adds to meta.json and what its references name.</summary>
    private static IEnumerable<PackageReference> Targets(Packages.RepackSpec spec)
    {
        var names = spec.AddDependencies.Select(d => d.FullName)
            .Concat(spec.References.Values.Select(v => v.Split(":/", 2)[0]));
        foreach (var name in names)
        {
            if (PackageReference.TryParse(name, out var reference, out _))
                yield return reference;
        }
    }

    private static string Full(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}
