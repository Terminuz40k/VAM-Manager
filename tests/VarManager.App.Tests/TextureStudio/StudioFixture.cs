using System.Globalization;
using System.Text;
using System.Windows.Media;
using VarManager.App.TextureStudio;
using VarManager.Core.Index;
using VarManager.Core.TextureSets;
using VarManager.Core.User;
using VarManager.Fixtures;
using VarManager.Core.Settings;
using VarManager.Textures.Daz;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// A synthetic library for the Texture Studio (T9-1): a look package with every face map and the body
/// diffuse maps, a body set package with body diffuse, specular and gloss, and a folder-only set, all
/// procedural PNGs; plus a DAZ folder (<see cref="SyntheticDaz"/>) or the user's samples for the .dsf files.
/// </summary>
internal sealed class StudioFixture : IDisposable
{
    public const int Size = 256;

    private readonly TempDirectory _temp = new();

    /// <param name="dazRoot">The DAZ folder to scan; null builds the synthetic one.</param>
    /// <param name="faceDiffuse">The look's face diffuse PNG for a tile size; a plain skin tile when null.</param>
    /// <param name="registry">The job types the studio runs (T9-4); the real ones when null.</param>
    /// <param name="lookVersion">The version of the look's package (Kestrel.Hana.N).</param>
    /// <param name="pickFile">Stands in for the image file dialog (T9-6).</param>
    /// <param name="pickFolder">Stands in for the folder dialog.</param>
    /// <param name="work">Where the studio's disk work runs; inline when null.</param>
    /// <param name="lookGenitals">False builds the look without a genitals diffuse (T5-6).</param>
    /// <param name="genitals">
    /// True gives the studio a genitals host (T11-8d): a VaM folder with the procedural FemaleBase maps of
    /// the T11-8 tests, the genitals UV template in the DAZ files folder, and settings of its own.
    /// </param>
    /// <param name="defaultDonor">The default donor in those settings (T11-8b), or null.</param>
    /// <param name="characters">The characters and UV sets the plugin reported (T13-3); none when null.</param>
    public StudioFixture(string? dazRoot = null, int size = Size, Func<int, byte[]>? faceDiffuse = null, JobRegistry? registry = null, int lookVersion = 1,
        Func<string, string?, string?>? pickFile = null, Func<string?, string?>? pickFolder = null, StudioWork? work = null, bool lookGenitals = true,
        bool genitals = false, string? defaultDonor = null,
        Func<IReadOnlyList<VarManager.Core.Shared.CharacterUvSet>>? characters = null)
    {
        _lookGenitals = lookGenitals;
        Data = Directory.CreateDirectory(_temp.Combine("VarManagerData")).FullName;
        var addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _addon = addon;
        _size = size;
        _faceDiffuse = faceDiffuse;

        BuildLook(lookVersion);

        var body = new VarBuilder("Moss", "Tan", 1);
        var bodySlots = new Dictionary<string, string>();
        foreach (var (zone, seed) in new[] { ("torso", 5), ("limbs", 6), ("genitals", 7) })
            bodySlots[zone + "DiffuseUrl"] = Add(body, $"{zone}D.png", Skin(size, 0.72f, 0.52f, 0.40f, seed));
        bodySlots["torsoSpecularUrl"] = Add(body, "torsoS.png", Grey(size, 0.35f));
        bodySlots["torsoGlossUrl"] = Add(body, "torsoG.png", Grey(size, 0.55f));
        body.AddTexturedPreset("Tan", bodySlots).Build(addon);

        // A folder of maps no preset points at: a body set, never a look.
        var loose = new VarBuilder("Ash", "Loose", 1);
        Add(loose, "TorsoD.png", Skin(64, 0.8f, 0.6f, 0.5f, 8));
        Add(loose, "LimbsD.png", Skin(64, 0.8f, 0.6f, 0.5f, 9));
        loose.Build(addon);

        Index = new LibraryScanner().FullScan(new ScanLocations(addon, null, null)).Index!;
        Sets = TextureSetCatalog.Build(Index, null, null);

        User = new UserStore(Data);
        User.Load();

        DazRoot = dazRoot ?? SyntheticDaz.Write(_temp.Combine("DAZ"));
        Daz = DazLibraryScanner.Scan(DazRoot);
        Paths = TextureStudioPaths.ForDataFolder(Data);
        Vam = Path.GetDirectoryName(addon)!;
        GenitalSettings.DefaultDonor = defaultDonor;
        StudioGenitalsHost? host = null;
        if (genitals)
        {
            // The procedural layout of the T11-8 tests (512 px): VaM's FemaleBase torso and genitals maps, and the template.
            var femaleBase = Directory.CreateDirectory(FemaleBaseMaps.Folder(Vam)).FullName;
            VarManager.Textures.Imaging.ImageIO.SavePng(VarManager.Textures.Tests.GenitalLayout.Torso(), Path.Combine(femaleBase, FemaleBaseMaps.TorsoDiffuse));
            VarManager.Textures.Imaging.ImageIO.SavePng(VarManager.Textures.Tests.GenitalLayout.Genitals(), Path.Combine(femaleBase, FemaleBaseMaps.GenitalsDiffuse));
            var templateFolder = Directory.CreateDirectory(Path.Combine(Paths.DazFilesFolder!, "UV Maps")).FullName;
            VarManager.Textures.Imaging.ImageIO.SavePng(VarManager.Textures.Tests.GenitalLayout.Template(), Path.Combine(templateFolder, GenitalTemplate.FileName));
            host = new StudioGenitalsHost
            {
                Settings = () => GenitalSettings,
                SaveSettings = () => SettingsSaves++,
                VamRoot = () => Vam,
                FromLibrary = sets => GenitalDonorFinder.FromLibrary(sets, Index, null, Vam),
                PickFile = pickFile,
            };
        }
        Studio = new TextureStudioSectionViewModel(() => Sets, User, (_, _) => Task.FromResult<ImageSource?>(null), Paths, pickFolder, work: work ?? StudioWork.Inline, registry: registry, pickFile: pickFile,
            genitals: host, characters: characters);
        Studio.SetDazScan(Daz);
        // Inline work: the reload and every tab refresh finish before the call returns.
        Studio.ReloadAsync().GetAwaiter().GetResult();
    }

    public string Data { get; }

    /// <summary>The VaM folder (AddonPackages' parent); with a genitals host it holds the FemaleBase maps.</summary>
    public string Vam { get; }

    /// <summary>The genitals donor settings the genitals host reads and saves (T11-8d).</summary>
    public GenitalDonorSettings GenitalSettings { get; } = new();

    /// <summary>How often the genitals host saved its settings.</summary>
    public int SettingsSaves { get; private set; }

    public PackageIndex Index { get; private set; }

    public IReadOnlyList<TextureSetEntry> Sets { get; private set; }

    public UserStore User { get; }

    public string DazRoot { get; }

    public DazLibraryScan Daz { get; }

    public TextureStudioPaths Paths { get; }

    public TextureStudioSectionViewModel Studio { get; }

    public string Combine(params string[] parts) => _temp.Combine(parts);

    /// <summary>Picks the look (Hana) and the body set (Tan).</summary>
    public void PickBoth()
    {
        Studio.Looks.Selected = Studio.Looks.Items.Single(i => i.Label == "Hana");
        Studio.BodySets.Selected = Studio.BodySets.Items.Single(i => i.Label == "Tan");
    }

    public void Dispose() => _temp.Dispose();

    private readonly string _addon;
    private readonly int _size;
    private readonly Func<int, byte[]>? _faceDiffuse;
    private readonly bool _lookGenitals;

    /// <summary>
    /// A package update (T9-4): adds version <paramref name="version"/> of the look's package next to
    /// the others, scans again and reloads the studio's sets.
    /// </summary>
    public void UpdateLook(int version)
    {
        BuildLook(version);
        Index = new LibraryScanner().FullScan(new ScanLocations(_addon, null, null)).Index!;
        Sets = TextureSetCatalog.Build(Index, null, null);
        Studio.ReloadAsync().GetAwaiter().GetResult();
    }

    private void BuildLook(int version)
    {
        var look = new VarBuilder("Kestrel", "Hana", version);
        var lookSlots = new Dictionary<string, string>();
        foreach (var (zone, seed) in new[] { ("face", 1), ("torso", 2), ("limbs", 3), ("genitals", 4) }.Where(z => _lookGenitals || z.Item1 != "genitals"))
            lookSlots[zone + "DiffuseUrl"] = Add(look, $"{zone}D.png", zone == "face" && _faceDiffuse is not null ? _faceDiffuse(_size) : Skin(_size, 0.86f, 0.68f, 0.58f, seed + version - 1));
        lookSlots["faceNormalUrl"] = Add(look, "faceN.png", FlatNormal(_size));
        lookSlots["faceSpecularUrl"] = Add(look, "faceS.png", Grey(_size, 0.4f));
        lookSlots["faceGlossUrl"] = Add(look, "faceG.png", Grey(_size, 0.6f));
        look.AddTexturedPreset("Hana", lookSlots, character: "Female 1").Build(_addon);
    }

    private static string Add(VarBuilder builder, string name, byte[] png)
    {
        var path = $"Custom/Atom/Person/Textures/{builder.Creator}/Skin/{name}";
        builder.AddFile(path, png);
        return "SELF:/" + path;
    }

    /// <summary>A skin-coloured tile with seeded pores and blotches, so tone statistics have spread.</summary>
    public static byte[] Skin(int size, float r, float g, float b, int seed)
    {
        var image = new PlanarImage(size, size, 3);
        var random = new Random(seed);
        for (var i = 0; i < size * size; i++)
        {
            var x = i % size;
            var y = i / size;
            var shade = 0.04f * MathF.Sin(x * 0.11f + seed) * MathF.Cos(y * 0.07f) + 0.03f * ((float)random.NextDouble() - 0.5f);
            image[0][i] = Math.Clamp(r + shade, 0, 1);
            image[1][i] = Math.Clamp(g + shade, 0, 1);
            image[2][i] = Math.Clamp(b + shade, 0, 1);
        }
        return ImageIO.EncodePng(image);
    }

    public static byte[] FlatNormal(int size)
    {
        var image = new PlanarImage(size, size, 3);
        Array.Fill(image[0], 0.5f);
        Array.Fill(image[1], 0.5f);
        Array.Fill(image[2], 1f);
        return ImageIO.EncodePng(image);
    }

    public static byte[] Grey(int size, float value)
    {
        var image = new PlanarImage(size, size, 1);
        Array.Fill(image[0], value);
        return ImageIO.EncodePng(image);
    }
}

/// <summary>
/// A made-up DAZ library (no DAZ content), as in the Textures tests' SyntheticSkinLibrary: a "figure" of
/// three unit quads in the groups Face, Torso and Legs, VaM's base layout and a "Victoria 4" UV set,
/// at the paths daz-requirements.json names, so the scan finds the g2f and v4 routes.
/// </summary>
internal static class SyntheticDaz
{
    private static readonly string[] Groups = ["Face", "Torso", "Legs"];

    /// <param name="symmetricFace">Centres the face quad on x = 0 (x −2.5 to 2.5 cm), so its two halves mirror onto each other (T9-2b).</param>
    public static string Write(string root, bool symmetricFace = false)
    {
        var allGroups = Groups.Concat(VamTileTable.Default.Tiles.Where(t => t.Mesh == VamTile.FigureMesh).SelectMany(t => t.MaterialGroups)).Distinct().ToArray();
        var g2f = Path.Combine(root, "data", "DAZ 3D", "Genesis 2", "Female");
        Directory.CreateDirectory(Path.Combine(g2f, "UV Sets", "DAZ 3D", "Base"));
        Directory.CreateDirectory(Path.Combine(g2f, "UV Sets", "DAZ 3D", "Victoria 4"));
        var vertices = new List<string>();
        var polys = new List<string>();
        var baseUv = new List<string>();
        var sourceUv = new List<string>();
        for (var q = 0; q < Groups.Length; q++)
        {
            foreach (var (x, y) in new[] { (0, 0), (1, 0), (1, 1), (0, 1) })
            {
                vertices.Add($"[{F(q == 0 && symmetricFace ? -2.5 + 5 * x : 10 * q + 5 * x)}, {F(5 * y)}, 0]");
                baseUv.Add($"[{F(0.1 + 0.8 * x)}, {F(0.1 + 0.8 * y)}]");
                sourceUv.Add($"[{F(0.2 + 0.6 * x)}, {F(0.2 + 0.6 * y)}]");
            }
            polys.Add($"[0, {q}, {4 * q}, {4 * q + 1}, {4 * q + 2}, {4 * q + 3}]");
        }
        File.WriteAllText(Path.Combine(g2f, "Genesis2Female.dsf"), $$"""
            { "geometry_library": [ { "id": "Genesis2Female",
              "vertices": { "values": [ {{string.Join(", ", vertices)}} ] },
              "polygon_material_groups": { "values": [ "{{string.Join("\", \"", allGroups)}}" ] },
              "polylist": { "values": [ {{string.Join(", ", polys)}} ] } } ] }
            """, Encoding.UTF8);
        UvSet(Path.Combine(g2f, "UV Sets", "DAZ 3D", "Base", "Base Female.dsf"), baseUv);
        UvSet(Path.Combine(g2f, "UV Sets", "DAZ 3D", "Victoria 4", "Victoria 4.dsf"), sourceUv);
        return root;
    }

    /// <summary>A V4 skin: FACE, TORSO and LIMBS maps, named so the assignment heuristics find them.</summary>
    public static string WriteSkin(string folder, int size = 64)
    {
        Directory.CreateDirectory(folder);
        foreach (var (name, seed) in new[] { ("FACE", 1), ("TORSO", 2), ("LIMBS", 3) })
            File.WriteAllBytes(Path.Combine(folder, $"skin_{name}.png"), StudioFixture.Skin(size, 0.8f, 0.6f, 0.5f, seed));
        return folder;
    }

    private static void UvSet(string path, List<string> uvs) =>
        File.WriteAllText(path, $$"""
            { "uv_set_library": [ { "id": "{{Path.GetFileNameWithoutExtension(path)}}", "vertex_count": {{uvs.Count}},
              "uvs": { "values": [ {{string.Join(", ", uvs)}} ] }, "polygon_vertex_indices": [] } ] }
            """, Encoding.UTF8);

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
