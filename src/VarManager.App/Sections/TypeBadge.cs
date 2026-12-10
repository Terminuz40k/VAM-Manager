using VarManager.Core.Index;
using VarManager.Core.Sorting;

namespace VarManager.App.Sections;

/// <summary>
/// U2-3: the colour-coded type badge on list rows and tiles. It doesn't classify anything itself: it
/// shows the D16-1 type (PackageTypes.json, with the Looks verdict and the user's Set type choice) in one
/// of seven colours. <see cref="Kind"/> picks the colour (the theme's <c>Type*Brush</c> keys);
/// <see cref="Label"/> is the text, so a hair package says "Hair" in the clothing colour.
/// </summary>
/// <remarks>
/// The mapping (D16-1 type → badge): Looks → look, Scenes → scene, Hair and Clothing → clothing,
/// Morphs → morph, Textures → texture, Plugins → other ("Plugin"), and Other → preset when the package
/// ships an appearance preset, else other. A type id this version doesn't know shows its own label as other.
/// </remarks>
public sealed record TypeBadge(string Kind, string Label)
{
    public const string Look = "look";
    public const string Texture = "texture";
    public const string Scene = "scene";
    public const string Clothing = "clothing";
    public const string Morph = "morph";
    public const string Preset = "preset";
    public const string Other = "other";

    /// <summary>The seven kinds, each with a colour in the theme.</summary>
    public static readonly IReadOnlyList<string> Kinds = [Look, Texture, Scene, Clothing, Morph, Preset, Other];

    public static readonly TypeBadge LookBadge = new(Look, "Look");
    public static readonly TypeBadge SceneBadge = new(Scene, "Scene");
    public static readonly TypeBadge HairBadge = new(Clothing, "Hair");
    public static readonly TypeBadge ClothingBadge = new(Clothing, "Clothing");
    public static readonly TypeBadge MorphBadge = new(Morph, "Morph");
    public static readonly TypeBadge TextureBadge = new(Texture, "Texture");
    public static readonly TypeBadge PluginBadge = new(Other, "Plugin");
    public static readonly TypeBadge PresetBadge = new(Preset, "Preset");
    public static readonly TypeBadge OtherBadge = new(Other, "Other");

    /// <summary>The badge for a package's D16-1 type; the record says whether an "Other" package is a preset.</summary>
    public static TypeBadge For(PackageTypeInfo type, IndexRecord record) => type.Type.Id switch
    {
        "Looks" => LookBadge,
        "Scenes" => SceneBadge,
        "Plugins" => PluginBadge,
        "Hair" => HairBadge,
        "Clothing" => ClothingBadge,
        "Morphs" => MorphBadge,
        "Textures" => TextureBadge,
        "Other" => record.Content?.AppearancePresets > 0 ? PresetBadge : OtherBadge,
        _ => new TypeBadge(Other, type.Type.Label),
    };

    /// <summary>The badge of a hair or clothing item (Assets).</summary>
    public static TypeBadge ForItem(bool isHair) => isHair ? HairBadge : ClothingBadge;

    /// <summary>"Kestrel · v3", "Kestrel" without a version, "v3" without a creator.</summary>
    public static string CreatorVersion(string? creator, int? version) =>
        (string.IsNullOrEmpty(creator), version) switch
        {
            (false, { } v) => $"{creator} · v{v}",
            (false, null) => creator!,
            (true, { } v) => $"v{v}",
            _ => "",
        };
}

/// <summary>
/// U2-3: where a package is, as a short coloured word on list rows and tiles. <see cref="Kind"/> picks the
/// colour (the theme's <c>Location*Brush</c> keys).
/// </summary>
public static class LocationKinds
{
    public const string Installed = "installed";
    public const string Archive = "archive";
    public const string Keep = "keep";
    public const string Inbox = "inbox";

    /// <summary>The kind of the place that counts most: installed, else kept, else the file's own place.</summary>
    public static string For(IReadOnlyList<PackageLocation> locations, PackageLocation own) =>
        locations.Contains(PackageLocation.AddonPackages) ? Installed
        : locations.Contains(PackageLocation.Keep) ? Keep
        : Of(own);

    public static string Of(PackageLocation location) => location switch
    {
        PackageLocation.AddonPackages => Installed,
        PackageLocation.Archive => Archive,
        PackageLocation.Keep => Keep,
        _ => Inbox,
    };

    /// <summary>"Installed", "Archived", "Kept" or "Inbox", for the tile.</summary>
    public static string Label(string kind) => kind switch
    {
        Installed => "Installed",
        Archive => "Archived",
        Keep => "Kept",
        _ => "Inbox",
    };
}
