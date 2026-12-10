using System.IO;
using VarManager.Core.Inbox;
using VarManager.Core.Pending;

namespace VarManager.App.Shell;

/// <summary>What a drop came to: the notice to show, and whether it needs the Inbox folder set first.</summary>
public sealed record FileDropResult(string Notice, int Staged, bool NeedsInboxFolder = false, bool IsError = false);

/// <summary>
/// U2-5: files dropped onto the window. .var files are staged as copies into the inbox folder (<see cref="InboxDrop"/>):
/// the drop stages, it doesn't copy at once, because every file action goes through the pending queue (hard rule 4).
/// </summary>
public sealed class FileDropHandler
{
    private readonly PendingQueue _queue;
    private readonly Func<(string? Folder, string? Problem)> _inbox;

    /// <param name="inbox">The inbox folder from Settings and its problem, if Settings has one; read at each drop.</param>
    public FileDropHandler(PendingQueue queue, Func<(string? Folder, string? Problem)> inbox)
    {
        _queue = queue;
        _inbox = inbox;
    }

    public const string NoInboxNotice = "Dropped files are copied into the Inbox folder, and none is set. Choose one in Settings, then drop them again.";

    public FileDropResult Drop(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return new FileDropResult("", 0);
        var (folder, problem) = _inbox();
        if (string.IsNullOrWhiteSpace(folder))
            return new FileDropResult(NoInboxNotice, 0, NeedsInboxFolder: true);
        if (problem is not null)
            return new FileDropResult($"The Inbox folder can't take dropped files: {problem} Fix it in Settings, then drop them again.", 0, NeedsInboxFolder: true, IsError: true);

        var plan = InboxDrop.Plan(paths, folder, _queue);
        try
        {
            var staged = InboxDrop.Stage(_queue, plan);
            return new FileDropResult(InboxDrop.Notice(plan, staged), staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FileDropResult($"The dropped files couldn't be staged: {ex.Message}", 0, IsError: true);
        }
    }
}
