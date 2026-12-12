using VarManager.Core.TextureSets;

namespace VarManager.Core.SkinBuilder;

/// <summary>
/// What a map in the Skin Builder tray is (T13-2): a plain tile map (face, torso, limbs or genitals
/// × diffuse, specular, gloss, normal), or one of the extras the converter writes (make-up face,
/// make-up and lip detail maps, a merged face detail, an eye map). Stored as strings, so a kind a newer
/// version adds reads in an older app (shown as itself, as "Other" would lose it).
/// </summary>
public static class SkinTrayKinds
{
    public const string MakeupFace = "makeup-face";
    public const string MakeupDetail = "makeup-detail";
    public const string LipMap = "lip-map";
    public const string LipDetail = "lip-detail";
    public const string LipDecal = "lip-decal";
    public const string FaceDetail = "face-detail";
    public const string FaceDecal = "face-decal";
    public const string FaceDetailMerged = "face-detail-merged";
    public const string Eye = "eye";
    public const string Other = "other";

    /// <summary>The map types a tile map can be; decal and detail are extras of their own.</summary>
    public static readonly IReadOnlyList<string> TileMapTypes = [TextureSlots.Diffuse, TextureSlots.Specular, TextureSlots.Gloss, TextureSlots.Normal];

    /// <summary>The kinds of the 16 tile maps, in VaM's order: face D, S, G, N, then torso, limbs, genitals.</summary>
    public static readonly IReadOnlyList<string> TileMaps =
        [.. TextureSlots.Zones.SelectMany(z => TileMapTypes.Select(m => Tile(z, m)))];

    /// <summary>Every kind, in the order the kind picker lists them.</summary>
    public static readonly IReadOnlyList<string> All =
        [.. TileMaps, MakeupFace, MakeupDetail, LipMap, LipDetail, LipDecal, FaceDetail, FaceDecal, FaceDetailMerged, Eye, Other];

    /// <summary>("face", "diffuse") → "face-diffuse".</summary>
    public static string Tile(string zone, string map) => zone + "-" + map;

    /// <summary>"Face D", "Makeup detail", …: the short label the tray shows.</summary>
    public static string Label(string? kind)
    {
        switch (kind)
        {
            case MakeupFace: return "Makeup face";
            case MakeupDetail: return "Makeup detail";
            case LipMap: return "Lip map (face)";
            case LipDetail: return "Lip detail";
            case LipDecal: return "Lip decal";
            case FaceDetail: return "Face detail";
            case FaceDecal: return "Face decal";
            case FaceDetailMerged: return "Face detail, merged";
            case Eye: return "Eye";
            case Other: case null: case "": return "Other";
        }
        if (TrySplitTile(kind, out var zone, out var map))
            return char.ToUpperInvariant(zone[0]) + zone[1..] + " " + MapLetter(map);
        return kind;
    }

    /// <summary>
    /// The skin preset slot a kind goes in by default, for the slot grid (T13-3): a tile map in its own
    /// slot, a make-up face in the face diffuse, detail maps in the face Detail slot (assumed default,
    /// checked in VaM at the Skin Builder gate), decals in the face Decal slot. Null for a plain lip map (black
    /// around the mouth), for an eye map (no eye slots in a skin preset) and for other files.
    /// </summary>
    public static (string Zone, string Map)? Slot(string? kind)
    {
        switch (kind)
        {
            // Not a lip map: it is black around the mouth. Its detail map goes in the Detail slot.
            case MakeupFace: return (TextureSlots.Face, TextureSlots.Diffuse);
            case MakeupDetail: case LipDetail: case FaceDetail: case FaceDetailMerged: return (TextureSlots.Face, TextureSlots.Detail);
            case LipDecal: case FaceDecal: return (TextureSlots.Face, TextureSlots.Decal);
        }
        return kind is not null && TrySplitTile(kind, out var zone, out var map) ? (zone, map) : null;
    }

    /// <summary>True for "face-diffuse" and the other 15 tile maps.</summary>
    public static bool IsTileMap(string? kind) => kind is not null && TrySplitTile(kind, out _, out _);

    /// <summary>Order in the tray: tile maps in VaM's order, then the extras, then kinds this version doesn't know.</summary>
    public static int Order(string? kind)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i], kind, StringComparison.Ordinal))
                return i;
        }
        return All.Count;
    }

    private static bool TrySplitTile(string kind, out string zone, out string map)
    {
        foreach (var z in TextureSlots.Zones)
        {
            foreach (var m in TileMapTypes)
            {
                if (string.Equals(kind, Tile(z, m), StringComparison.Ordinal))
                {
                    zone = z;
                    map = m;
                    return true;
                }
            }
        }
        zone = map = "";
        return false;
    }

    private static string MapLetter(string map) => map switch
    {
        TextureSlots.Diffuse => "D",
        TextureSlots.Specular => "S",
        TextureSlots.Gloss => "G",
        TextureSlots.Normal => "N",
        _ => map,
    };
}

/// <summary>The tools that send to the tray, as stored in a group; strings, so a newer tool reads in an older app.</summary>
public static class SkinTrayTools
{
    public const string Convert = "convert";
    public const string BodySwap = "body-swap";
    public const string Cleanup = "cleanup";
    public const string Brows = "brows";
    public const string Genitals = "genitals";
    public const string MergeLayers = "merge-layers";
    public const string SetJob = "set-job";

    /// <summary>"Convert", "Set job", …; a tool this version doesn't know shows as stored.</summary>
    public static string Label(string? tool) => tool switch
    {
        Convert => "Convert",
        BodySwap => "Body swap",
        Cleanup => "Cleanup",
        Brows => "Brows",
        Genitals => "Genitals",
        MergeLayers => "Merge layers",
        SetJob => "Set job",
        null or "" => "Files",
        _ => tool,
    };
}
