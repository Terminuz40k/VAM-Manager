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
    private readonly Func<bool> _isApplying;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<IReadOnlyList<string?>> _copyOnlyFolders;

    /// <param name="inbox">The inbox folder from Settings and its problem, if Settings has one; read at each drop.</param>
    /// <param name="isApplying">True while Pending's Apply runs: the queue is then changed on Apply's thread, so a drop waits.</param>
    /// <param name="clock">For the drop's group name; the local time by default.</param>
    /// <param name="copyOnlyFolders">U2-6: AddonPackages and the archive; a Shift+drop copies files from them instead of moving them.</param>
    public FileDropHandler(PendingQueue queue, Func<(string? Folder, string? Problem)> inbox, Func<bool>? isApplying = null, Func<DateTimeOffset>? clock = null,
        Func<IReadOnlyList<string?>>? copyOnlyFolders = null)
    {
        _copyOnlyFolders = copyOnlyFolders ?? (() => []);
        _queue = queue;
        _inbox = inbox;
        _isApplying = isApplying ?? (() => false);
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public const string ApplyingNotice = "An Apply is running. Wait until it finishes, then drop the files again.";

    public const string NoInboxNotice = "Dropped files are copied into the Inbox folder, and none is set. Choose one in Settings, then drop them again.";

    /// <param name="move">U2-6: the drop was made with Shift held: the files are moved into the inbox, not copied.</param>
    public FileDropResult Drop(IReadOnlyList<string> paths, bool move = false)
    {
        if (paths.Count == 0)
            return new FileDropResult("", 0);
        var (folder, problem) = _inbox();
        if (string.IsNullOrWhiteSpace(folder))
            return new FileDropResult(NoInboxNotice, 0, NeedsInboxFolder: true);
        if (problem is not null)
            return new FileDropResult($"The Inbox folder can't take dropped files: {problem} Fix it in Settings, then drop them again.", 0, NeedsInboxFolder: true, IsError: true);

        // Apply runs the queue on a worker thread; staging meanwhile would change it under Apply's feet.
        if (_isApplying())
            return new FileDropResult(ApplyingNotice, 0);

        try
        {
            var plan = InboxDrop.Plan(paths, folder, _queue, move, _copyOnlyFolders());
            var staged = InboxDrop.Stage(_queue, plan, _clock());
            return new FileDropResult(InboxDrop.Notice(plan, staged), staged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FileDropResult($"The dropped files couldn't be staged: {ex.Message}", 0, IsError: true);
        }
    }
}
