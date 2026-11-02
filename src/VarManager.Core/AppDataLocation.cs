namespace VarManager.Core;

/// <summary>All app data lives in VarManagerData next to the exe, so the app stays portable.</summary>
public static class AppDataLocation
{
    public const string FolderName = "VarManagerData";

    public static string DefaultDirectory => Path.Combine(AppContext.BaseDirectory, FolderName);
}
