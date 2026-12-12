using System.IO;
using VarManager.Core.SkinBuilder;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// U3-1: the plain words the Texture Studio uses for parts of the skin, maps and files, in one place.
/// The technical name belongs in a tooltip.
/// </summary>
public static class StudioNames
{
    /// <summary>"Face", "Torso", "Limbs", "Genitals"; an unknown zone shows as written.</summary>
    public static string Part(string zone) => zone.Length == 0 ? "" : char.ToUpperInvariant(zone[0]) + zone[1..];

    /// <summary>"Colour" for a diffuse map, "Relief" for a normal map, and so on.</summary>
    public static string Map(string map) => map switch
    {
        TextureSlots.Diffuse => "Colour",
        TextureSlots.Normal => "Relief",
        TextureSlots.Specular => "Shine",
        TextureSlots.Gloss => "Gloss",
        TextureSlots.Detail => "Fine detail",
        TextureSlots.Decal => "Overlay",
        _ => Part(map),
    };

    /// <summary>What a finished map is, from its tray kind (<see cref="SkinTrayKinds"/>): the part, and the map in plain words.</summary>
    public static (string Part, string Map) Kind(string? kind)
    {
        switch (kind)
        {
            case SkinTrayKinds.MakeupFace: return ("Face", "Make-up");
            case SkinTrayKinds.MakeupDetail: return ("Face", "Make-up detail");
            case SkinTrayKinds.LipMap: return ("Lips", "Colour");
            case SkinTrayKinds.LipDetail: return ("Lips", "Fine detail");
            case SkinTrayKinds.LipDecal: return ("Lips", "Overlay");
            case SkinTrayKinds.FaceDetailMerged: return ("Face", "Fine detail, combined");
            case SkinTrayKinds.Eye: return ("Eyes", "Colour");
        }
        return SkinTrayKinds.Slot(kind) is { } slot ? (Part(slot.Zone), Map(slot.Map)) : ("Other", "Other map");
    }

    /// <summary>What a file that isn't a finished map is for: a check picture, a report or the copy of the job.</summary>
    public static string OtherFile(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff")
            return "Picture for checking";
        var name = Path.GetFileNameWithoutExtension(path);
        if (extension == ".json" && (name.Equals("job", StringComparison.OrdinalIgnoreCase) || name.StartsWith("job_", StringComparison.OrdinalIgnoreCase)))
            return "Copy of the settings";
        return extension is ".json" or ".txt" or ".csv" ? "Report" : "File";
    }

    /// <summary>The last two folders of a path ("Textures\Example"): enough to recognise it; the tooltip has all of it.</summary>
    public static string ShortFolder(string folder)
    {
        var parts = folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 2 ? string.Join('\\', parts) : string.Join('\\', parts[^2..]);
    }

    /// <summary>"1 look", "312 looks".</summary>
    public static string Count(int count, string one) => count == 1 ? "1 " + one : $"{count} {one}s";
}
