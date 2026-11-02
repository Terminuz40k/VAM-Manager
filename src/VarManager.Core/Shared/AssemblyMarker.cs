namespace VarManager.Core.Shared
{
    /// <summary>
    /// Marker type so tests and callers can reach this assembly. Plugin-compatible code lives in
    /// this folder: no System.IO, no System.Text.Json, no async, conservative C# (see CLAUDE.md).
    /// </summary>
    public static class AssemblyMarker
    {
    }
}
