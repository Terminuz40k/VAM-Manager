using System.ComponentModel;
using System.Runtime.InteropServices;

namespace VarManager.Core.Files;

public interface IRecycleBin
{
    /// <summary>Moves the file to the Recycle Bin, silently. Throws if Windows refuses.</summary>
    void Send(string path);
}

/// <summary>The Windows Recycle Bin through the shell, without any UI.</summary>
public sealed class WindowsRecycleBin : IRecycleBin
{
    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    public void Send(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException("File not found.", full);

        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = full + "\0\0", // double-null-terminated list
            // FOF_WANTNUKEWARNING overrides FOF_NOCONFIRMATION for one case: if the file can't go to
            // the Recycle Bin (too big, no bin on that drive), Windows asks before deleting it for good
            // instead of doing so silently.
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING),
        };
        var rc = SHFileOperation(ref op);
        if (rc != 0)
            throw new IOException($"Couldn't move {full} to the Recycle Bin (shell error 0x{rc:X}).", new Win32Exception(rc));
        if (op.fAnyOperationsAborted)
            throw new IOException($"Moving {full} to the Recycle Bin was cancelled.");
        if (File.Exists(full))
            throw new IOException($"{full} is still there after sending it to the Recycle Bin.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
