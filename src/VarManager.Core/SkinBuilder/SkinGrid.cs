using VarManager.Core.SkinPresets;

namespace VarManager.Core.SkinBuilder;

/// <summary>What filling the grid from a tray group did.</summary>
/// <param name="Filled">The slots that got a map.</param>
/// <param name="Missing">The slots left as they were because every map the group has for them is gone from the disk.</param>
public sealed record SkinGridFill(IReadOnlyList<(SkinRegion Region, SkinMap Map)> Filled, IReadOnlyList<(SkinRegion Region, SkinMap Map)> Missing);

/// <summary>
/// The skin preset being built (T13-3): which map is in each of the 24 slots (4 regions by 6 maps), the
/// character, VaM's genital auto-blend, and the skin sliders (<see cref="Sliders"/>, T13-4). <see cref="WriteTo"/> puts all of it in a
/// <see cref="SkinPreset"/>; nothing here touches the disk (<see cref="SkinGridStore"/> saves it).
/// </summary>
/// <remarks>
/// <b>Which map fills a slot</b> when a group has several (<see cref="Best"/>): the plain map of the region
/// before a make-up face; a merged face detail before another face detail. A lip map, and make-up and lip
/// detail maps and decals, are extras the user chooses: they never fill a slot by themselves. A file that
/// is gone is passed over for the next one.
/// </remarks>
public sealed class SkinGrid(SkinGridFile file)
{
    /// <summary>The grid's rows.</summary>
    public static readonly IReadOnlyList<SkinRegion> Regions = [SkinRegion.Face, SkinRegion.Torso, SkinRegion.Limbs, SkinRegion.Genitals];

    /// <summary>The grid's columns.</summary>
    public static readonly IReadOnlyList<SkinMap> Maps = [SkinMap.Diffuse, SkinMap.Specular, SkinMap.Gloss, SkinMap.Normal, SkinMap.Detail, SkinMap.Decal];

    /// <summary>The stored form.</summary>
    public SkinGridFile File { get; } = file;

    /// <summary>The skin sliders, colours and Face and Nails choices (T13-4).</summary>
    public SkinSliders Sliders { get; } = new(file);

    /// <summary>The map in a slot, or null when the slot is empty.</summary>
    public SkinSlotEntry? this[SkinRegion region, SkinMap map]
    {
        get
        {
            var key = SkinPreset.TextureKey(region, map);
            return File.Slots.FirstOrDefault(s => string.Equals(s.Slot, key, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>The filled slots in grid order.</summary>
    public IReadOnlyList<SkinSlotEntry> Filled =>
        [.. Regions.SelectMany(r => Maps.Select(m => this[r, m])).Where(e => e is not null).Select(e => e!)];

    public bool IsEmpty => Filled.Count == 0;

    // ---- Filling ------------------------------------------------------------------------------

    /// <summary>The slot a tray kind goes in, or null for an eye map and other files.</summary>
    public static (SkinRegion Region, SkinMap Map)? SlotOf(string? kind) =>
        SkinTrayKinds.Slot(kind) is { } slot && Enum.TryParse<SkinRegion>(slot.Zone, true, out var region) && Enum.TryParse<SkinMap>(slot.Map, true, out var map)
            ? (region, map) : null;

    /// <summary>The maps of a group that go in a slot, the one that fills it by itself first; extras after it.</summary>
    public static IReadOnlyList<SkinTrayItem> Candidates(SkinTrayGroup group, SkinRegion region, SkinMap map) =>
        [.. group.Items.Where(i => SlotOf(i.Kind) == (region, map)).OrderBy(i => Rank(i.Kind) ?? int.MaxValue)];

    /// <summary>The map that fills a slot by itself, or null when the group has none (or only missing files or extras).</summary>
    public static SkinTrayItem? Best(SkinTrayGroup group, SkinRegion region, SkinMap map, Func<string, bool> isMissing) =>
        Candidates(group, region, map).FirstOrDefault(i => Rank(i.Kind) is not null && !isMissing(i.Path));

    /// <summary>True when the group has a map that fills a slot by itself.</summary>
    public static bool CanFill(SkinTrayGroup group) => group.Items.Any(i => SlotOf(i.Kind) is not null && Rank(i.Kind) is not null);

    /// <summary>Lower fills first; null for an extra, which only the user puts in a slot.</summary>
    private static int? Rank(string kind) => kind switch
    {
        SkinTrayKinds.LipMap or SkinTrayKinds.LipDetail or SkinTrayKinds.LipDecal or SkinTrayKinds.MakeupDetail => null,
        SkinTrayKinds.MakeupFace or SkinTrayKinds.FaceDetail => 1,
        _ => 0,
    };

    /// <summary>
    /// A new send arrived: an empty grid is filled from it, and a whole converted skin replaces a grid the
    /// user hasn't changed by hand. Otherwise the grid is left alone and null is returned, so maps of two
    /// looks never mix and no choice is lost.
    /// </summary>
    public SkinGridFill? FillFromSend(SkinTrayGroup group, Func<string, bool> isMissing)
    {
        if (!IsEmpty && (File.Edited || !IsConverted(group)))
            return null;
        // A send with nothing to put in never empties the grid.
        if (!Regions.Any(r => Maps.Any(m => Best(group, r, m, isMissing) is not null)))
            return null;
        RemoveSlots();
        File.Edited = false;
        return FillSlots(group, isMissing);
    }

    /// <summary>
    /// The user's Fill grid: the group's maps replace what is in their slots; the other slots keep theirs. It is
    /// the user's choice of maps, also on an empty grid, so a later send no longer replaces it by itself.
    /// </summary>
    public SkinGridFill Fill(SkinTrayGroup group, Func<string, bool> isMissing)
    {
        var fill = FillSlots(group, isMissing);
        File.Edited |= fill.Filled.Count > 0;
        return fill;
    }

    private SkinGridFill FillSlots(SkinTrayGroup group, Func<string, bool> isMissing)
    {
        var filled = new List<(SkinRegion, SkinMap)>();
        var missing = new List<(SkinRegion, SkinMap)>();
        foreach (var region in Regions)
        {
            foreach (var map in Maps)
            {
                if (Best(group, region, map, isMissing) is { } item)
                {
                    Set(region, map, Entry(group, item));
                    filled.Add((region, map));
                }
                else if (Candidates(group, region, map).Any(i => Rank(i.Kind) is not null))
                    missing.Add((region, map));
            }
        }
        return new SkinGridFill(filled, missing);
    }

    /// <summary>The user puts a tray map in a slot.</summary>
    public void Put(SkinRegion region, SkinMap map, SkinTrayGroup group, SkinTrayItem item)
    {
        Set(region, map, Entry(group, item));
        File.Edited = true;
    }

    /// <summary>The user picks a file for a slot; nothing is known about its UV set.</summary>
    public void PutFile(SkinRegion region, SkinMap map, string path)
    {
        Set(region, map, new SkinSlotEntry { Path = path });
        File.Edited = true;
    }

    /// <summary>The user empties a slot; true when it held a map.</summary>
    public bool Clear(SkinRegion region, SkinMap map)
    {
        if (this[region, map] is not { } entry)
            return false;
        File.Slots.Remove(entry);
        File.Edited = !IsEmpty;
        return true;
    }

    /// <summary>The user starts over: every slot empty, and the character follows the maps again.</summary>
    public void ClearAll()
    {
        RemoveSlots();
        File.Edited = false;
        File.Character = "";
        File.CharacterChosen = false;
    }

    /// <summary>Empties the slots this version knows; an entry with another name (a newer version's) is kept.</summary>
    private void RemoveSlots()
    {
        foreach (var entry in Filled)
            File.Slots.Remove(entry);
    }

    private void Set(SkinRegion region, SkinMap map, SkinSlotEntry entry)
    {
        entry.Slot = SkinPreset.TextureKey(region, map);
        File.Slots.RemoveAll(s => string.Equals(s.Slot, entry.Slot, StringComparison.OrdinalIgnoreCase));
        File.Slots.Add(entry);
    }

    private static SkinSlotEntry Entry(SkinTrayGroup group, SkinTrayItem item) => new()
    {
        Path = item.Path,
        Kind = item.Kind,
        Source = SourceLabel(group),
        UvSet = IsConverted(group) ? SkinCharacters.ConvertedUvSet : "",
        Character = IsConverted(group) ? "" : group.Character,
    };

    internal const string SourceSeparator = " · ";

    /// <summary>Where a send came from, for the user: "Convert · demo", or the tool alone.</summary>
    internal static string SourceLabel(SkinTrayGroup group) =>
        group.Source.Length > 0 ? SkinTrayTools.Label(group.Tool) + SourceSeparator + group.Source : SkinTrayTools.Label(group.Tool);

    /// <summary>A Convert run or a bulk set job: a whole skin, made for VaM's base female layout.</summary>
    private static bool IsConverted(SkinTrayGroup group) => group.Tool is SkinTrayTools.Convert or SkinTrayTools.SetJob;

    // ---- Genital auto-blend -------------------------------------------------------------------

    /// <summary>A genitals diffuse is in its slot, so VaM's colour blend is off: it would paint over it.</summary>
    public bool HasGenitalsDiffuse => this[SkinRegion.Genitals, SkinMap.Diffuse] is not null;

    /// <summary>A genitals specular, gloss or normal is in its slot, so VaM's blend of those is off.</summary>
    public bool HasGenitalsSurface =>
        this[SkinRegion.Genitals, SkinMap.Specular] is not null || this[SkinRegion.Genitals, SkinMap.Gloss] is not null || this[SkinRegion.Genitals, SkinMap.Normal] is not null;

    /// <summary>What the preset gets: the user's choice, but off while a genitals diffuse is in its slot.</summary>
    public bool AutoBlendTextures => File.AutoBlendGenitalTextures && !HasGenitalsDiffuse;

    /// <summary>What the preset gets: the user's choice, but off while a genitals specular, gloss or normal is in its slot.</summary>
    public bool AutoBlendSurface => File.AutoBlendGenitalSpecGlossNormalTextures && !HasGenitalsSurface;

    // ---- Preset -------------------------------------------------------------------------------

    /// <summary>
    /// Writes the whole work into a preset, for the preview, the package and saving: the character, the 24 slots,
    /// the genital auto-blend, and the sliders with the Face and Nails choices; everything else
    /// in the preset stays as it is. A value that is already right isn't touched, so an unchanged preset stays
    /// byte-identical. An empty slot is written as "" (VaM's empty slot), or left out when the preset doesn't
    /// list it and resets what it doesn't list. Without a character the preset's own is kept.
    /// </summary>
    /// <param name="url">The URL the preset gets for a map: the file's path, or where it will be once installed or packaged.</param>
    public void WriteTo(SkinPreset preset, Func<SkinSlotEntry, string> url)
    {
        if (File.Character.Length > 0 && preset.Character != File.Character)
            preset.Character = File.Character;
        foreach (var region in Regions)
        {
            foreach (var map in Maps)
            {
                var current = preset.GetTextureUrl(region, map);
                var value = this[region, map] is { } entry ? url(entry) : "";
                if (current == value || (current is null && value.Length == 0 && preset.SetUnlistedParamsToDefault == true))
                    continue;
                preset.SetTextureUrl(region, map, value);
            }
        }
        if (preset.AutoBlendGenitalTextures != AutoBlendTextures)
            preset.AutoBlendGenitalTextures = AutoBlendTextures;
        if (preset.AutoBlendGenitalSpecGlossNormalTextures != AutoBlendSurface)
            preset.AutoBlendGenitalSpecGlossNormalTextures = AutoBlendSurface;
        if (preset.AutoBlendGenitalLightenDarken != File.AutoBlendGenitalLightenDarken)
            preset.AutoBlendGenitalLightenDarken = File.AutoBlendGenitalLightenDarken;
        if (preset.AutoBlendGenitalHueOffset != File.AutoBlendGenitalHueOffset)
            preset.AutoBlendGenitalHueOffset = File.AutoBlendGenitalHueOffset;
        if (preset.AutoBlendGenitalSaturationOffset != File.AutoBlendGenitalSaturationOffset)
            preset.AutoBlendGenitalSaturationOffset = File.AutoBlendGenitalSaturationOffset;
        Sliders.WriteTo(preset);
    }
}
