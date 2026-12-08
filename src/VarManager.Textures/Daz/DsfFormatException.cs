namespace VarManager.Textures.Daz;

/// <summary>
/// A .dsf file that can't be read as the geometry or UV set it should be. The message always names
/// the file, because a UV set from the wrong product or a half-copied library is the usual cause
/// and the user has to find the file to fix it.
/// </summary>
public sealed class DsfFormatException : Exception
{
    public DsfFormatException(string source, string problem, Exception? inner = null)
        : base($"{source}: {problem}", inner)
    {
        FileName = source;
    }

    /// <summary>The file path (or archive entry) that failed.</summary>
    public string FileName { get; }
}
