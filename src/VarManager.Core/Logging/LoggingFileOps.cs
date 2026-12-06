using VarManager.Core.Packages;
using VarManager.Core.Files;

namespace VarManager.Core.Logging;

/// <summary>
/// Wraps <see cref="IFileOps"/> so every call, dry-runs included, writes exactly one action log
/// entry. The app only ever hands out file operations through this wrapper.
/// </summary>
public sealed class LoggingFileOps : IFileOps
{
    private readonly IFileOps _inner;
    private readonly IActionLog _log;
    private readonly Func<DateTimeOffset> _clock;

    public LoggingFileOps(IFileOps inner, IActionLog log, Func<DateTimeOffset>? clock = null)
    {
        _inner = inner;
        _log = log;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public FileOpResult Copy(string source, string destination, FileOpOptions options) =>
        Log(_inner.Copy(source, destination, options));

    public FileOpResult Move(string source, string destination, FileOpOptions options) =>
        Log(_inner.Move(source, destination, options));

    public FileOpResult Delete(string path, string? verifiedArchiveCopy, FileOpOptions options, RepackDerivation? derivation = null) =>
        Log(_inner.Delete(path, verifiedArchiveCopy, options, derivation));

    public FileOpResult Replace(string path, Action<string> write, Func<string, string?>? verify, FileOpOptions options) =>
        Log(_inner.Replace(path, write, verify, options));

    public FileOpResult Extract(string package, string entry, string destination, FileOpOptions options) =>
        Log(_inner.Extract(package, entry, destination, options));

    private FileOpResult Log(FileOpResult result)
    {
        try
        {
            _log.Append(ActionLogEntry.From(result, _clock()));
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file operation already happened and can't be undone; say loudly that it went unlogged.
            var note = $"The action log couldn't be written: {ex.Message}";
            return result with { Message = result.Message is null ? note : $"{result.Message} {note}" };
        }
    }
}
