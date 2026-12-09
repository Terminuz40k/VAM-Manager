using VarManager.Core.Files;
using VarManager.Core.Logging;

namespace VarManager.Core.Undo;

/// <summary>
/// One earlier Apply as the action log shows it (D18-1): the lines it wrote, oldest first. Lines
/// with an Apply id are grouped by it; older lines, written before the id existed, are grouped by
/// time (<see cref="Legacy"/>), best effort.
/// </summary>
public sealed record AppliedRun(string Key, Guid? ApplyId, IReadOnlyList<ActionLogEntry> Lines, bool Legacy)
{
    public DateTimeOffset Started => Lines[0].Timestamp;

    public DateTimeOffset Finished => Lines[^1].Timestamp;

    /// <summary>The lines that changed something: done, not a dry run.</summary>
    public IEnumerable<ActionLogEntry> Changes => Lines.Where(l => l.Result == FileOpOutcome.Done && !l.DryRun);

    /// <summary>How many pending entries (or, for older lines, files) the Apply changed.</summary>
    public int EntryCount => Changes.Select(l => l.EntryId?.ToString() ?? l.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    /// <summary>"Disable ×3, Strip dependencies", or for older lines "Move ×2, Copy".</summary>
    public string Describe()
    {
        var names = Changes
            .GroupBy(l => l.EntryId?.ToString() ?? l.Source + "|" + l.Action, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First().EntryAction ?? ActionName(g.First().Action))
            .GroupBy(n => n, StringComparer.Ordinal)
            .Select(g => g.Count() == 1 ? g.Key : $"{g.Key} ×{g.Count():N0}");
        return string.Join(", ", names);
    }

    internal static string ActionName(FileOpKind kind) => kind switch
    {
        FileOpKind.Recycle => "Recycle Bin",
        FileOpKind.Replace => "Repack",
        _ => kind.ToString(),
    };
}

public static class ApplyHistory
{
    /// <summary>Older lines (no Apply id) further apart than this belong to different Applies.</summary>
    public static readonly TimeSpan LegacyGap = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Every Apply that changed something, newest first. <paramref name="lines"/> is the action log in
    /// file order (oldest first). Dry-run lines are left out; for older lines they also end a group.
    /// </summary>
    public static IReadOnlyList<AppliedRun> From(IEnumerable<ActionLogEntry> lines)
    {
        var runs = new List<AppliedRun>();
        var byId = new Dictionary<Guid, List<ActionLogEntry>>();
        var order = new List<object>(); // Guid for an id'd run, List<ActionLogEntry> for a legacy one
        List<ActionLogEntry>? legacy = null;

        foreach (var line in lines)
        {
            if (line.DryRun)
            {
                legacy = null;
                continue;
            }
            if (line.ApplyId is { } id)
            {
                legacy = null;
                if (!byId.TryGetValue(id, out var list))
                {
                    byId[id] = list = [];
                    order.Add(id);
                }
                list.Add(line);
                continue;
            }
            if (legacy is null || line.Timestamp - legacy[^1].Timestamp > LegacyGap || line.Timestamp < legacy[^1].Timestamp)
            {
                legacy = [];
                order.Add(legacy);
            }
            legacy.Add(line);
        }

        foreach (var item in order)
        {
            var run = item is Guid id
                ? new AppliedRun(id.ToString("N"), id, byId[id], Legacy: false)
                : new AppliedRun("legacy-" + ((List<ActionLogEntry>)item)[0].Timestamp.UtcTicks, null, (List<ActionLogEntry>)item, Legacy: true);
            if (run.Changes.Any())
                runs.Add(run);
        }
        runs.Reverse();
        return runs;
    }
}
