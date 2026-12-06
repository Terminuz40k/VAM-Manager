using VarManager.Core.Archive;
using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.Core.Inbox;

/// <summary>What to do with an inbox file (docs/SPEC.md, "Inbox").</summary>
public enum InboxAction
{
    /// <summary>Move it into AddonPackages. No archive copy is kept (R1-1).</summary>
    Import,
    /// <summary>Move it to the archive.</summary>
    ArchiveOnly,
    /// <summary>Remove it from the inbox: for good when an identical copy is archived, else to the Recycle Bin.</summary>
    Delete,
    /// <summary>A re-upload: keep it in the archive under <c>_reuploads\&lt;date&gt;\</c>, stay on the installed file.</summary>
    KeepBoth,
    /// <summary>A re-upload: archive the installed file and install the re-upload in its place.</summary>
    KeepBothAndSwitch,
    /// <summary>Leave it in the inbox.</summary>
    Skip,
}

/// <summary>
/// The suggested action per class, the actions each class allows, and the pending queue steps for
/// each action. Files are moved, so a package is kept in one place: AddonPackages when it is
/// installed, the archive when it isn't (R1-1). An inbox file is only ever deleted for good against
/// a verified archive copy (hard rules 2 and 3); every step goes through the queue, so nothing runs
/// before Apply.
/// </summary>
public static class InboxActions
{
    public const string ImportAction = "Import from inbox";
    public const string ArchiveAction = "Archive from inbox";
    public const string DeleteAction = "Delete from inbox";
    public const string KeepBothAction = "Keep re-upload";
    public const string SwitchAction = "Switch to re-upload";

    public static InboxAction Suggested(InboxClass c) => c switch
    {
        InboxClass.Duplicate => InboxAction.Delete,
        InboxClass.Reupload => InboxAction.KeepBoth,
        InboxClass.OlderVersion => InboxAction.ArchiveOnly,
        InboxClass.NewerVersion or InboxClass.New => InboxAction.Import,
        _ => InboxAction.Skip,
    };

    /// <summary>The actions offered for a class; Keep both is for re-uploads only.</summary>
    public static IReadOnlyList<InboxAction> Allowed(InboxClass c) => c switch
    {
        InboxClass.Duplicate => [InboxAction.Delete, InboxAction.Skip],
        InboxClass.Reupload => [InboxAction.KeepBoth, InboxAction.KeepBothAndSwitch, InboxAction.Skip, InboxAction.Delete],
        InboxClass.Unrecognised => [InboxAction.Skip, InboxAction.Delete],
        _ => [InboxAction.Import, InboxAction.ArchiveOnly, InboxAction.Delete, InboxAction.Skip],
    };

    /// <summary>"Import", "Archive only", "Delete", "Keep both", "Skip".</summary>
    public static string Name(InboxAction action) => action switch
    {
        InboxAction.Import => "Import",
        InboxAction.ArchiveOnly => "Archive only",
        InboxAction.Delete => "Delete",
        InboxAction.KeepBoth => "Keep both",
        InboxAction.KeepBothAndSwitch => "Keep both, switch",
        _ => "Skip",
    };

    /// <summary>
    /// Keep both and switch: the installed file goes to the archive, as Archive does it (moved, or
    /// deleted against an identical archive copy, or kept in <c>_reuploads</c> when the archive has a
    /// different file under its name), then the re-upload moves into its place.
    /// </summary>
    private static PendingEntry? StageSwitch(PendingQueue queue, InboxItem item, string file, string archiveRoot, string title, PackageIndex? index, out string? problem)
    {
        problem = null;
        var installed = item.SameName.Where(r => r.Location == PackageLocation.AddonPackages).ToList();
        if (installed.Count == 0)
        {
            problem = "It isn't installed, so there is nothing to switch; use Keep both.";
            return null;
        }
        if (installed.Count > 1)
        {
            problem = "It is installed more than once; remove the duplicate first.";
            return null;
        }
        if (index is null)
        {
            problem = "Refresh first, so the installed file's archive copy is known.";
            return null;
        }
        var current = installed[0];
        var plan = new DisablePlanner().Plan([current], archiveRoot, index)[0];
        if (plan.Outcome != DisablePlanOutcome.Staged)
        {
            problem = $"The installed file can't be archived: {plan.Reason}";
            return null;
        }
        List<PendingStep> steps = [.. DisablePlanner.Steps(plan), PendingStep.Move(file, current.Path)];
        return queue.Stage(SwitchAction, title, steps);
    }

    /// <summary>
    /// Stages the action for one classified file. Returns null when nothing is staged (Skip), or the
    /// reason it can't be staged as a string in <paramref name="problem"/>.
    /// </summary>
    /// <param name="index">The index, to find the installed file's archive copy when switching; optional otherwise.</param>
    public static PendingEntry? Stage(PendingQueue queue, InboxItem item, InboxAction action, string? archiveRoot, string? addonPackages, out string? problem, PackageIndex? index = null)
    {
        problem = null;
        if (action == InboxAction.Skip)
            return null;
        if (!Allowed(item.Class).Contains(action))
        {
            problem = $"{Name(action)} doesn't apply to this file.";
            return null;
        }

        var file = item.Record.Path;
        var fileName = Path.GetFileName(file);
        var title = $"{Name(action)} {item.Record.FullName ?? fileName}";

        if (action == InboxAction.Delete)
        {
            // A duplicate with an identical archive copy goes for good; anything else to the Recycle Bin.
            var archived = item.Identical is { Location: PackageLocation.Archive } copy ? copy.Path : null;
            var step = archived is null ? PendingStep.Recycle(file) : PendingStep.Delete(file, archived);
            var warnings = archived is null ? new[] { "No identical copy in the archive: it goes to the Recycle Bin." } : null;
            return queue.Stage(DeleteAction, title, [step], warnings);
        }

        if (action == InboxAction.Import)
            return StageImport(queue, file, fileName, title, addonPackages, out problem);

        if (string.IsNullOrEmpty(archiveRoot))
        {
            problem = "Choose an archive folder in Settings first.";
            return null;
        }
        if (item.Record.Creator is not { } creator)
        {
            problem = "The file name isn't Creator.Package.Version.var.";
            return null;
        }

        var creatorFolder = ArchivePlanner.CreatorFolder(archiveRoot, creator);
        if (action is InboxAction.KeepBoth or InboxAction.KeepBothAndSwitch)
        {
            // Dated by the file's own modified date (CLAUDE.md hard rule 1).
            var date = File.GetLastWriteTime(file).ToString("yyyy-MM-dd");
            var destination = Path.Combine(creatorFolder, IndexRecord.ReuploadsFolder, date, fileName);
            if (action == InboxAction.KeepBoth)
                return queue.Stage(KeepBothAction, title, [PendingStep.Move(file, destination)]);
            return StageSwitch(queue, item, file, archiveRoot, title, index, out problem);
        }

        var archiveCopy = Path.Combine(creatorFolder, fileName);
        if (File.Exists(archiveCopy))
        {
            problem = "A file with that name is already in the archive. It is never overwritten.";
            return null;
        }
        return queue.Stage(ArchiveAction, title, [PendingStep.Move(file, archiveCopy)]);
    }

    /// <summary>Import: the inbox file moves into the top of AddonPackages (R1-1).</summary>
    private static PendingEntry? StageImport(PendingQueue queue, string file, string fileName, string title, string? addonPackages, out string? problem)
    {
        problem = null;
        if (string.IsNullOrEmpty(addonPackages))
        {
            problem = "Choose your VaM folder in Settings first.";
            return null;
        }
        var installed = Path.Combine(addonPackages, fileName);
        if (File.Exists(installed))
        {
            problem = "A file with that name is already in AddonPackages. It is never overwritten.";
            return null;
        }
        return queue.Stage(ImportAction, title, [PendingStep.Move(file, installed)]);
    }
}
