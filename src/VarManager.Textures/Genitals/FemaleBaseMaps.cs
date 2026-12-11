namespace VarManager.Textures.Genitals;

/// <summary>
/// VaM's stock female maps in <c>&lt;VaM&gt;/Custom/Atom/Person/Textures/FemaleBase</c>, read in place
/// (texture rule 1: never copied, never written).
/// </summary>
/// <remarks>
/// The folder holds two genitals diffuse maps. <c>genitalsD.png</c> (4096 px) is the torso map with the
/// genital paint on it: outside the graft it matches <c>torsoD.jpg</c>, which is what the inner/ring
/// classification and the opening zone compare against (docs/phase2/T11-8-genitals-tile.md 1). The
/// smaller <c>genitalsD.jpg</c> has white everywhere outside the graft islands, so comparing it with
/// the torso would mark the whole ring as changed; it isn't used. Any <c>*_backup</c> file is never read.
/// </remarks>
public static class FemaleBaseMaps
{
    public const string TorsoDiffuse = "torsoD.jpg";

    public const string GenitalsDiffuse = "genitalsD.png";

    /// <summary>The FemaleBase folder of a VaM install.</summary>
    public static string Folder(string vamRoot) =>
        Path.Combine(vamRoot, "Custom", "Atom", "Person", "Textures", "FemaleBase");

    /// <summary>torsoD and genitalsD of a FemaleBase folder; throws <see cref="FileNotFoundException"/> naming a missing one.</summary>
    public static (string Torso, string Genitals) Find(string femaleBaseFolder)
    {
        var torso = Path.Combine(femaleBaseFolder, TorsoDiffuse);
        var genitals = Path.Combine(femaleBaseFolder, GenitalsDiffuse);
        foreach (var path in new[] { torso, genitals })
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"VaM's {Path.GetFileName(path)} isn't in {femaleBaseFolder}. It ships with VaM in Custom/Atom/Person/Textures/FemaleBase.", path);
        }
        return (torso, genitals);
    }
}
