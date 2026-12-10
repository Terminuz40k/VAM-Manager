using VarManager.Core.Pending;

namespace VarManager.Core.Inbox;

/// <summary>One dropped .var file to copy into the inbox folder.</summary>
public sealed record InboxDropCopy(string Source, string Destination);

/// <summary>
/// What a drop of files onto the window comes to (U2-5): the .var files to copy into the inbox, and the rest by
/// file name, each with why it is left out.
/// </summary>
public sealed record InboxDropPlan(
    IReadOnlyList<InboxDropCopy> Copies,
    IReadOnlyList<string> NotVar,
    IReadOnlyList<string> AlreadyInInbox,
    IReadOnlyList<string> NameTaken,
    IReadOnlyList<string> AlreadyStaged,
    IReadOnlyList<string> Missing)
{
    public bool IsEmpty => Copies.Count == 0;
}

/// <summary>
/// U2-5: .var files dropped onto the window go into the inbox folder, and from there through the normal inbox flow;
/// nothing is installed directly. The copy is staged in the pending queue (hard rule 4: nothing touches the disk before
/// Apply), as a verified copy that never overwrites and leaves the dropped file where it is. Apply writes the action log
/// line with the file's SHA-256, as for every copy.
/// <para>
/// Rules: only files ending in .var are taken; anything else is named as ignored. A dropped folder gives the .var files
/// directly inside it (not its subfolders); a folder without any is named as ignored. A file whose name the inbox
/// already holds is skipped, never overwritten, and so is one already in the inbox folder or already staged to be
/// copied there. Two dropped files with the same name: the first is taken.
/// </para>
/// </summary>
public static class InboxDrop
{
    /// <summary>The Pending screen's group for these copies.</summary>
    public const string Action = "Copy into inbox";

    public const string Extension = ".var";

    /// <summary>Works out what a drop of <paramref name="dropped"/> (files and folders) stages, without touching the disk.</summary>
    /// <param name="inboxFolder">The inbox folder from Settings, checked by the caller.</param>
    /// <param name="queue">The pending queue, to leave out files already staged for the inbox; null to skip that check.</param>
    public static InboxDropPlan Plan(IEnumerable<string> dropped, string inboxFolder, PendingQueue? queue = null)
    {
        var inbox = Path.GetFullPath(inboxFolder);
        var staged = new HashSet<string>(
            (queue?.Entries ?? []).SelectMany(e => e.Steps)
                .Where(s => s.Kind == PendingStepKind.Copy || s.Kind == PendingStepKind.Move)
                .Select(s => s.Destination).OfType<string>(),
            StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var copies = new List<InboxDropCopy>();
        var notVar = new List<string>();
        var inInbox = new List<string>();
        var taken = new List<string>();
        var alreadyStaged = new List<string>();
        var missing = new List<string>();

        foreach (var path in Expand(dropped, notVar, missing))
        {
            var name = Path.GetFileName(path);
            if (!name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            {
                notVar.Add(name);
                continue;
            }
            var full = Path.GetFullPath(path);
            var destination = Path.Combine(inbox, name);
            if (SameFolder(Path.GetDirectoryName(full), inbox))
                inInbox.Add(name);
            else if (staged.Contains(destination))
                alreadyStaged.Add(name);
            else if (File.Exists(destination) || !names.Add(name))
                taken.Add(name);
            else
                copies.Add(new InboxDropCopy(full, destination));
        }
        return new InboxDropPlan(copies, notVar, inInbox, taken, alreadyStaged, missing);
    }

    /// <summary>
    /// Stages one copy entry per file, in one group named with the drop's time, so two drops stay apart on the Pending
    /// screen; returns how many were staged.
    /// </summary>
    public static int Stage(PendingQueue queue, InboxDropPlan plan, DateTimeOffset droppedAt)
    {
        if (plan.Copies.Count == 0)
            return 0;
        var files = plan.Copies.Count == 1 ? "1 dropped file" : $"{plan.Copies.Count:N0} dropped files";
        var group = $"{Action} · {files} · {droppedAt.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}";
        return queue.StageMany(plan.Copies.Select(c => new PendingStaging(
            Action, $"Copy {Path.GetFileName(c.Source)} into the inbox", [PendingStep.Copy(c.Source, c.Destination)], Group: group))).Count;
    }

    /// <summary>
    /// The notice after a drop: what was staged, that the files arrive in the Inbox after Apply, and what was left
    /// out and why.
    /// </summary>
    public static string Notice(InboxDropPlan plan, int staged)
    {
        var parts = new List<string>();
        if (staged > 0)
        {
            parts.Add(staged == 1
                ? "Staged 1 dropped file to copy into the inbox. Press Apply and it shows in the Inbox list; the original stays where it is."
                : $"Staged {staged:N0} dropped files to copy into the inbox. Press Apply and they show in the Inbox list; the originals stay where they are.");
        }
        else
        {
            parts.Add("Nothing to copy into the inbox.");
        }
        AddNames(parts, "Ignored, only .var files are taken", plan.NotVar);
        AddNames(parts, "Already in the inbox folder", plan.AlreadyInInbox);
        AddNames(parts, "Skipped, the inbox already has a file with that name", plan.NameTaken);
        AddNames(parts, "Already staged", plan.AlreadyStaged);
        AddNames(parts, "Not found", plan.Missing);
        return string.Join(" ", parts);
    }

    /// <summary>Files as they are; a folder gives the files directly inside it, or its own name as ignored when it has no .var file.</summary>
    private static IEnumerable<string> Expand(IEnumerable<string> dropped, List<string> notVar, List<string> missing)
    {
        foreach (var path in dropped)
        {
            if (File.Exists(path))
            {
                yield return path;
            }
            else if (Directory.Exists(path))
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(path, "*" + Extension, SearchOption.TopDirectoryOnly)
                        .Where(f => f.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                        .Order(StringComparer.OrdinalIgnoreCase).ToArray();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    files = [];
                }
                if (files.Length == 0)
                    notVar.Add(FolderName(path));
                foreach (var file in files)
                    yield return file;
            }
            else
            {
                missing.Add(Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            }
        }
    }

    /// <summary>Two folders are the same, whatever their trailing separator (a drive root such as D:\ keeps its own).</summary>
    public static bool SameFolder(string? a, string b) =>
        a is not null && string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);

    private static string FolderName(string path) =>
        "folder " + Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) + " (no .var files directly inside)";

    private static void AddNames(List<string> parts, string label, IReadOnlyList<string> names)
    {
        if (names.Count == 0)
            return;
        const int shown = 5;
        var list = string.Join(", ", names.Take(shown));
        if (names.Count > shown)
            list += $" and {names.Count - shown:N0} more";
        parts.Add($"{label}: {list}.");
    }
}
