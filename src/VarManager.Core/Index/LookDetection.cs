using VarManager.Core.Shared;
using VarManager.Core.User;

namespace VarManager.Core.Index;

/// <summary>Runs the shared <see cref="LookHeuristic"/> on an index record, with the user's override.</summary>
public static class LookDetection
{
    public static LookFacts Facts(IndexRecord record)
    {
        var content = record.Content;
        if (content is null)
            return new LookFacts(0, []);
        return new LookFacts(content.AppearancePresets, content.Scenes.Select(s => new LookScene(s.Persons, s.Props)).ToList());
    }

    /// <summary>The verdict for a record; a manual override for its Creator.Package wins.</summary>
    public static LookVerdict For(IndexRecord record, LookOverride manual = LookOverride.None) =>
        record.Unreadable && manual == LookOverride.None
            ? new LookVerdict(false, "The package couldn't be read", false)
            : LookHeuristic.Resolve(Facts(record), manual.AsChoice());

    public static LookVerdict For(IndexRecord record, UserStore user) => For(record, user.LookOverride(record.PackageId));
}
