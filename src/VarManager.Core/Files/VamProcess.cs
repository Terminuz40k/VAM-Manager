using System.Diagnostics;

namespace VarManager.Core.Files;

public interface IVamProcessDetector
{
    bool IsVamRunning();
}

/// <summary>Looks for a running VaM.exe. A process check, not file watching (CLAUDE.md hard rules 5 and 6).</summary>
public sealed class VamProcessDetector : IVamProcessDetector
{
    public const string ProcessName = "VaM";

    public bool IsVamRunning()
    {
        var processes = Process.GetProcessesByName(ProcessName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var p in processes)
                p.Dispose();
        }
    }
}
