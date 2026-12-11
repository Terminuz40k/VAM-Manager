using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Data;
using VarManager.Core.Packages;
using VarManager.Core.Shared;
using VarManager.Core.SkinPresets;
using VarManager.Core.TextureSets;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Looks;

/// <summary>
/// "look" (T8-2, docs/phase2/SPEC.md section 10): a generated look as VaM files. Writes the look's
/// textures, a textured appearance preset and the look's own job file into the output folder, laid out
/// the way they go into the VaM folder:
/// <list type="bullet">
/// <item><c>Custom/Atom/Person/Textures/VarManager/&lt;Creator&gt;/&lt;Look&gt;/&lt;slot&gt;_&lt;hash&gt;.png</c> and <c>job_&lt;hash&gt;.json</c></item>
/// <item><c>Custom/Atom/Person/Appearance/VarManager/&lt;Creator&gt;/&lt;Look&gt;/Preset_&lt;Look&gt;_&lt;hash&gt;.vap</c></item>
/// </list>
/// The output folder is a staging folder; <see cref="GeneratedLookStager"/> stages the copies into VaM
/// as pending changes (T0-1 decision). Nothing here writes into VaM.
/// </summary>
/// <remarks>
/// <para>Inputs: the first is the look's appearance, a <c>.vap</c> preset or a scene <c>.json</c> (its
/// Person atom becomes a preset through Phase 1's <see cref="PresetTransform"/>). The others are texture
/// maps, one per slot in <c>slots</c>. A plain file (a generated map) is copied into the look's texture
/// folder: a PNG byte for byte, anything else re-encoded as a lossless 8-bit PNG. A package input (a
/// map chosen from another set) isn't copied: the preset points at it by its VaM reference.</para>
/// <para>Parameters: <c>creator</c> and <c>look</c> (folder names, required), <c>slots</c> (comma-separated
/// slot keys such as <c>torsoDiffuseUrl</c> or <c>torsoDiffuse</c>, one per map input, in order) and
/// <c>atom</c> (the Person atom of a scene; default the first), <c>material</c> (T6-3, SPEC 7.3:
/// <c>character</c>, the default, keeps the look's skin material as it is; <c>set</c> takes the
/// specular, gloss and bump settings from <c>setMaterial</c>, the body set's values; see
/// <see cref="LookMaterial"/>). <c>uvSet</c> (T8-3) records the VaM UV set the textures are made
/// for ("Base Female"); it stays in the kept job file, where the plugin reads it to warn when a
/// Person's character uses another UV set. <c>character</c> (T8-3) is the character to set when the
/// look's preset names none (see <see cref="ApplyCharacter"/>). Apart from the texture paths, the
/// chosen material group and that character the preset is the look's own, unchanged.</para>
/// <para>The job file kept with the look holds no absolute paths: its inputs are the look's own files
/// (relative to the job file) or VaM package references, and it has no <c>output</c> or
/// <c>packages</c>. Running it again gives the same files, byte for byte.</para>
/// </remarks>
public sealed class LookJob : IJobHandler
{
    public const string TypeName = "look";

    /// <summary>The look's texture folder root inside the VaM folder.</summary>
    public const string TexturesRoot = "Custom/Atom/Person/Textures/VarManager";

    /// <summary>The look's preset folder root inside the VaM folder.</summary>
    public const string AppearanceRoot = PresetTransform.AppearanceRoot + "/VarManager";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["creator", "look", "slots", "atom", "material", "setMaterial", "uvSet", "character", "genitalsTile"];

    /// <summary>A look job, ready for <see cref="GeneratedLookService.Generate"/> (which fills in the output and packages folders).</summary>
    /// <param name="appearance">The look's preset or scene: a VaM reference, a .var path with entry, or a file.</param>
    /// <param name="maps">Slot key (<c>torsoDiffuseUrl</c>) to its map, in the order to write them.</param>
    /// <param name="setMaterial">
    /// The body set's specular, gloss and bump settings (<see cref="LookMaterial.ReadSurface"/>) to use
    /// instead of the look's (T6-3); null keeps the look's skin material as it is.
    /// </param>
    /// <param name="uvSet">The VaM UV set the maps are made for ("Base Female"); null records none.</param>
    /// <param name="character">The character to set when the look's preset names none; null sets none.</param>
    /// <param name="genitalsTile">
    /// True when the genitals maps are a Var Manager genitals tile (T11-8c): VaM's genital auto-blend is
    /// set off, so VaM shows the tile as it is (see <see cref="ApplyGenitalsTile"/>).
    /// </param>
    public static JobFile Create(string appearance, string creator, string look, IEnumerable<KeyValuePair<string, string>> maps, string? atom = null, int seed = 0,
        IReadOnlyDictionary<string, string>? setMaterial = null, string? uvSet = null, string? character = null, bool genitalsTile = false)
    {
        var list = maps.ToList();
        var parameters = new JsonObject
        {
            ["creator"] = LookNames.Check(creator, "creator"),
            ["look"] = LookNames.Check(look, "look"),
            ["slots"] = string.Join(",", list.Select(m => SlotKey(m.Key))),
        };
        if (!string.IsNullOrEmpty(atom))
            parameters["atom"] = atom;
        if (setMaterial is not null)
        {
            parameters["material"] = LookMaterial.FromSet;
            var values = new JsonObject();
            foreach (var key in LookMaterial.SurfaceKeys)
            {
                var given = setMaterial.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (given.Key is not null)
                    values[key] = given.Value;
            }
            parameters["setMaterial"] = values;
        }
        if (!string.IsNullOrWhiteSpace(uvSet))
            parameters["uvSet"] = uvSet.Trim();
        if (!string.IsNullOrWhiteSpace(character))
            parameters["character"] = character.Trim();
        if (genitalsTile)
            parameters["genitalsTile"] = true;
        return new JobFile
        {
            Type = TypeName,
            Inputs = [appearance, .. list.Select(m => m.Value)],
            Parameters = parameters,
            Seed = seed,
        };
    }

    /// <summary>The VaM-relative folder of a look's textures: <c>Custom/Atom/Person/Textures/VarManager/Creator/Look</c>.</summary>
    public static string TextureFolder(string creator, string look) => $"{TexturesRoot}/{creator}/{look}";

    /// <summary>The VaM-relative folder of a look's preset.</summary>
    public static string PresetFolder(string creator, string look) => $"{AppearanceRoot}/{creator}/{look}";

    public void Run(JobContext context)
    {
        var creator = LookNames.Check(context.Parameters.GetString("creator", null), "creator");
        var look = LookNames.Check(context.Parameters.GetString("look", null), "look");
        var slots = ParseSlots(context.Parameters.GetString("slots", ""));
        var material = LookMaterial.ParseChoice(context.Parameters.GetString("material", null));
        var setMaterial = LookMaterial.ParseSetMaterial(context.Parameters.Find("setMaterial"));
        if (material == LookMaterial.FromSet && !context.Parameters.Has("setMaterial"))
            throw new JobException("look: \"material\" is \"set\" but the job has no \"setMaterial\" with the body set's settings.");
        if (context.Inputs.Count == 0)
            throw new JobException("look: the job has no inputs; the first is the look's preset or scene.");
        if (context.Inputs.Count - 1 != slots.Count)
            throw new JobException($"look: {slots.Count} slot(s) in \"slots\" but {context.Inputs.Count - 1} map input(s); give one slot per map, in order.");

        var textureFolder = TextureFolder(creator, look);
        var textures = context.Output.In(textureFolder);
        var presets = context.Output.In(PresetFolder(creator, look));
        var stored = new List<(string Input, string? Package, string Sha256)>();

        // The look's appearance, as a preset.
        var source = context.Inputs[0];
        var sourceBytes = ReadAll(source);
        var package = PackageFullName(source);
        var preset = BaseAppearance(source, sourceBytes, package, context.Parameters.GetString("atom", null), out var resolvedLoose);
        var dropAtom = false;
        if (source.IsPackage)
        {
            stored.Add((Reference(source), Path.GetFileName(source.VarPath), Sha(sourceBytes)));
        }
        else
        {
            // A loose file whose relative texture paths were made VaM-relative is kept as the preset it
            // became, so running the kept job again needs neither its old folder nor the atom.
            var keptBytes = resolvedLoose ? new UTF8Encoding(false).GetBytes(JsonLite.Write(preset)) : sourceBytes;
            var copy = textures.Write("source", resolvedLoose ? ".vap" : Extension(source), keptBytes);
            stored.Add((Path.GetFileName(copy.Path), null, Sha(keptBytes)));
            dropAtom = resolvedLoose;
        }

        // The maps: copied into the look's folder, or referenced in their package.
        var assigned = new List<(string Slot, string Path)>();
        for (var i = 0; i < slots.Count; i++)
        {
            var input = context.Inputs[i + 1];
            if (input.IsPackage)
            {
                var reference = Reference(input);
                assigned.Add((slots[i], reference));
                stored.Add((reference, Path.GetFileName(input.VarPath), context.Job.ResolvedInputs?[i + 1].Sha256 ?? Sha(ReadAll(input))));
                continue;
            }
            var bytes = ReadAll(input);
            var stem = slots[i][..^3]; // torsoDiffuseUrl → torsoDiffuse
            var written = IsPng(bytes)
                ? textures.Write(stem, ".png", bytes)
                : textures.WritePng(stem, input.LoadImage().Image);
            var name = Path.GetFileName(written.Path);
            assigned.Add((slots[i], textureFolder + "/" + name));
            stored.Add((name, null, Sha(File.ReadAllBytes(written.Path))));
        }

        SetTextures(preset, assigned);
        var notes = new List<string>();
        if (context.Parameters.GetBool("genitalsTile", false))
            notes.Add(ApplyGenitalsTile(preset, slots));
        if (material == LookMaterial.FromSet)
            notes.AddRange(LookMaterial.Apply(preset, setMaterial));
        if (context.Parameters.GetString("character", null) is { } character && !string.IsNullOrWhiteSpace(character))
            notes.Add(ApplyCharacter(preset, character.Trim(), context.Parameters.GetString("uvSet", null)));
        if (notes.Count > 0) // at the top of the output folder: never staged into VaM
            context.Output.Write("look-log", ".txt", new UTF8Encoding(false).GetBytes(string.Concat(notes.Select(n => n + "\n"))));
        presets.Write("Preset_" + look, ".vap", new UTF8Encoding(false).GetBytes(JsonLite.Write(preset)));
        textures.Write("job", ".json", StoredJob(context.Job, stored, dropAtom));
    }

    /// <summary>
    /// The job file kept with the look: the same type, parameters and seed, inputs that need no
    /// absolute path, and no output or packages folder.
    /// </summary>
    private static byte[] StoredJob(JobFile job, List<(string Input, string? Package, string Sha256)> inputs, bool dropAtom)
    {
        var copy = job.Clone();
        if (dropAtom)
        {
            foreach (var key in copy.Parameters.Select(p => p.Key).Where(k => k.Equals("atom", StringComparison.OrdinalIgnoreCase)).ToList())
                copy.Parameters.Remove(key);
        }
        copy.Inputs = inputs.Select(i => i.Input).ToList();
        copy.ResolvedInputs = inputs.Select(i => new ResolvedInput { Input = i.Input, Package = i.Package, Sha256 = i.Sha256 }).ToList();
        var node = JsonNode.Parse(copy.ToJson())!.AsObject();
        node.Remove("output");
        node.Remove("packages");
        var text = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return new UTF8Encoding(false).GetBytes(text);
    }

    /// <summary>"torsoDiffuse, faceNormalUrl" → the slot keys ("torsoDiffuseUrl", "faceNormalUrl"), each once.</summary>
    internal static List<string> ParseSlots(string? text)
    {
        var slots = new List<string>();
        foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var key = SlotKey(part);
            if (slots.Contains(key, StringComparer.Ordinal))
                throw new JobException($"look: slot \"{key}\" is given twice.");
            slots.Add(key);
        }
        return slots;
    }

    /// <summary>A slot name in any casing, with or without "Url", as VaM's key ("torsoDiffuseUrl").</summary>
    internal static string SlotKey(string name)
    {
        var text = name.Trim();
        if (text.EndsWith("url", StringComparison.OrdinalIgnoreCase))
            text = text[..^3];
        foreach (var zone in TextureSlots.Zones)
        {
            foreach (var map in TextureSlots.Maps)
            {
                if (string.Equals(text, zone + map, StringComparison.OrdinalIgnoreCase))
                    return TextureSlots.Key(zone, map);
            }
        }
        throw new JobException($"look: \"{name}\" isn't a texture slot. Slots are <zone><Map>Url: zones {string.Join(", ", TextureSlots.Zones)}; maps {string.Join(", ", TextureSlots.Maps)}.");
    }

    /// <summary>The input's appearance as a preset object (JsonLite's dictionaries), with SELF:/ and relative texture paths made absolute references.</summary>
    private static Dictionary<string, object> BaseAppearance(JobInput source, byte[] bytes, string? package, string? atom, out bool resolvedLoose)
    {
        resolvedLoose = false;
        var text = new UTF8Encoding(false).GetString(bytes).TrimStart('﻿');
        var extension = Extension(source);
        string presetText;
        if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            List<string> atoms;
            try
            {
                atoms = PresetTransform.PersonAtoms(text);
            }
            catch (FormatException ex)
            {
                throw new JobException($"look: the scene \"{source.Source}\" isn't valid JSON: {ex.Message}", ex);
            }
            var id = string.IsNullOrEmpty(atom) ? atoms.FirstOrDefault() : atom;
            if (id is null)
                throw new JobException($"look: the scene \"{source.Source}\" has no Person atom.");
            // Without a package there is nothing for SELF:/ to name; "SELF" leaves it as it is.
            var presets = PresetTransform.Extract(text, id, package ?? "SELF")
                ?? throw new JobException($"look: the scene \"{source.Source}\" has no Person atom \"{id}\". Person atoms: {string.Join(", ", atoms)}.");
            presetText = presets.Appearance;
        }
        else if (extension.Equals(".vap", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(atom))
                throw new JobException("look: \"atom\" only applies to a scene; the first input is a preset.");
            presetText = package is null ? text : text.Replace("SELF:/", package + ":/", StringComparison.Ordinal);
        }
        else
        {
            throw new JobException($"look: the first input is the look's preset (.vap) or scene (.json), not \"{source.Source}\".");
        }

        object parsed;
        try
        {
            parsed = JsonLite.Parse(presetText);
        }
        catch (FormatException ex)
        {
            throw new JobException($"look: \"{source.Source}\" isn't valid JSON: {ex.Message}", ex);
        }
        if (parsed is not Dictionary<string, object> preset || !preset.TryGetValue("storables", out var storables) || storables is not List<object>)
            throw new JobException($"look: \"{source.Source}\" isn't a preset: it has no storables.");

        // A texture named relative to the saved file's folder only works there: name its package entry instead.
        if (package is not null && TexturesStorable(preset, create: false) is { } existing)
        {
            var entry = source.Package!.Entry;
            foreach (var key in existing.Keys.Where(k => TextureSlots.TryParseKey(k, out _, out _)).ToList())
            {
                if (existing[key] is string path && path.Length > 0 && TexturePaths.LocalEntry(path, entry) is { } local)
                    existing[key] = package + ":/" + local;
            }
        }
        else if (!source.IsPackage && TexturesStorable(preset, create: false) is { } loose)
        {
            resolvedLoose = ResolveLoose(loose, source.FilePath!);
        }
        return preset;
    }

    /// <summary>
    /// A loose preset or scene's texture paths relative to its own folder, made VaM-relative
    /// (<c>Saves/scene/torsoD.jpg</c>). The VaM folder is the one the file lies in (under its Custom or
    /// Saves folder, with an AddonPackages folder next to them); a path that can't be resolved inside it
    /// is refused. True when a path was changed.
    /// </summary>
    private static bool ResolveLoose(Dictionary<string, object> textures, string file)
    {
        var relative = textures.Keys.Where(k => TextureSlots.TryParseKey(k, out _, out _)
                && textures[k] is string p && p.Length > 0 && !p.StartsWith("SELF:/", StringComparison.OrdinalIgnoreCase)
                && TexturePaths.LocalEntry(p, "x") is not null)
            .ToList();
        if (relative.Count == 0)
            return false;
        var vam = VamFolderOf(file)
            ?? throw new JobException($"look: \"{file}\" names textures relative to its folder ({textures[relative[0]]}), and it isn't inside a VaM folder's Custom or Saves folder, so they can't be found. Use a preset saved in VaM, or one from a package.");
        var folder = Path.GetDirectoryName(file)!;
        foreach (var key in relative)
        {
            var value = (string)textures[key];
            var full = Path.GetFullPath(Path.Combine(folder, value.Replace('/', Path.DirectorySeparatorChar)));
            var vamRelative = Path.GetRelativePath(vam, full).Replace('\\', '/');
            if (Path.IsPathRooted(vamRelative) || vamRelative.StartsWith("../", StringComparison.Ordinal) || vamRelative == ".."
                || !(vamRelative.StartsWith("Custom/", StringComparison.OrdinalIgnoreCase) || vamRelative.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase)))
                throw new JobException($"look: the texture \"{value}\" ({key}) of \"{file}\" isn't under the VaM folder's Custom or Saves folder, so VaM can't load it from a preset elsewhere.");
            textures[key] = vamRelative;
        }
        return true;
    }

    /// <summary>The deepest folder above <paramref name="file"/> that holds it under Custom/ or Saves/ and has an AddonPackages folder: VaM's.</summary>
    private static string? VamFolderOf(string file)
    {
        for (var dir = Path.GetDirectoryName(Path.GetFullPath(file)); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            var rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
            if ((rel.StartsWith("Custom/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase))
                && Directory.Exists(Path.Combine(dir, "AddonPackages")))
                return dir;
        }
        return null;
    }

    /// <summary>
    /// Sets the character a look's textures fit (T8-3, SPEC 12 "As built"), only where that is safe:
    /// <list type="bullet">
    /// <item>A preset that names a character keeps it: the look is unchanged.</item>
    /// <item>A preset with a <c>geometry</c> storable but no character gets <paramref name="character"/>.
    /// That storable already sets the Person's morphs, hair and clothing, so the preset becomes what VaM
    /// itself saves for a full appearance.</item>
    /// <item>A preset without a <c>geometry</c> storable gets none: one holding only the character could
    /// reset the Person's morphs, hair and clothing (the preset sets unlisted values to their defaults).
    /// It keeps the Person's character, and the plugin warns when that character's UV set differs.</item>
    /// </list>
    /// Returns a line for the look's log saying which it was.
    /// </summary>
    internal static string ApplyCharacter(Dictionary<string, object> preset, string character, string? uvSet)
    {
        var storables = (List<object>)preset["storables"];
        var geometry = storables.OfType<Dictionary<string, object>>()
            .FirstOrDefault(s => s.TryGetValue("id", out var id) && id is string text && text.Equals("geometry", StringComparison.OrdinalIgnoreCase));
        var forSet = string.IsNullOrWhiteSpace(uvSet) ? "" : $" (UV set {uvSet.Trim()})";
        if (geometry is null)
            return $"character: not set to {character}{forSet}: the look's preset has no geometry storable, and one holding only the character could reset the Person's morphs, hair and clothing. The preset keeps the Person's character; the plugin warns when its UV set differs.";
        if (geometry.TryGetValue("character", out var named) && named is string name && name.Trim().Length > 0)
            return $"character: kept {name}, which the look's preset names (not {character}{forSet}).";
        geometry["character"] = character;
        return $"character: set to {character}{forSet}; the look's preset named none.";
    }

    /// <summary>
    /// A look whose genitals maps are a Var Manager genitals tile (T11-8c, docs/phase2/T11-8-genitals-tile.md
    /// 3.4): VaM's own genital auto-blend (the torso diffuse blended with its built-in template) is set
    /// off, so the tile shows as it is. <c>autoBlendGenitalTextures</c> goes off when the look sets the
    /// genitals diffuse; <c>autoBlendGenitalSpecGlossNormalTextures</c> when it sets a genitals specular,
    /// gloss or normal map (without one, VaM's blend of the torso's maps is still what the ring needs).
    /// Returns a line for the look's log.
    /// </summary>
    internal static string ApplyGenitalsTile(Dictionary<string, object> preset, IReadOnlyList<string> slots)
    {
        bool Has(string map) => slots.Contains(TextureSlots.Key(TextureSlots.Genitals, map), StringComparer.Ordinal);
        var diffuse = Has(TextureSlots.Diffuse);
        var other = Has(TextureSlots.Specular) || Has(TextureSlots.Gloss) || Has(TextureSlots.Normal);
        if (!diffuse && !other)
            return "genitals tile: the look sets no genitals map, so VaM's genital auto-blend is left as it is.";
        var textures = TexturesStorable(preset, create: true)!;
        var off = new List<string>();
        if (diffuse)
        {
            SetFlag(textures, SkinPreset.AutoBlendGenitalTexturesKey);
            off.Add(SkinPreset.AutoBlendGenitalTexturesKey);
        }
        if (other)
        {
            SetFlag(textures, SkinPreset.AutoBlendGenitalSpecGlossNormalTexturesKey);
            off.Add(SkinPreset.AutoBlendGenitalSpecGlossNormalTexturesKey);
        }
        return $"genitals tile: {string.Join(" and ", off)} set off, so VaM shows the genitals tile as it is.";
    }

    /// <summary>Sets a flag to "false" (VaM's spelling: booleans as strings), keeping an existing key's spelling and place.</summary>
    private static void SetFlag(Dictionary<string, object> storable, string key)
    {
        var existing = storable.Keys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? key;
        storable[existing] = "false";
    }

    private static void SetTextures(Dictionary<string, object> preset, List<(string Slot, string Path)> assigned)
    {
        if (assigned.Count == 0)
            return;
        var textures = TexturesStorable(preset, create: true)!;
        foreach (var (slot, path) in assigned)
            textures[slot] = path; // an existing slot keeps its place (and VaM's spelling); a new one goes last
    }

    private static Dictionary<string, object>? TexturesStorable(Dictionary<string, object> preset, bool create)
    {
        var storables = (List<object>)preset["storables"];
        var found = storables.OfType<Dictionary<string, object>>()
            .FirstOrDefault(s => s.TryGetValue("id", out var id) && id is string text && text.Equals("textures", StringComparison.OrdinalIgnoreCase));
        if (found is not null || !create)
            return found;
        var added = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["id"] = "textures" };
        storables.Add(added);
        return added;
    }

    /// <summary>The input as a VaM reference: <c>Creator.Package.latest:/…</c> as written, or the exact version of a .var path.</summary>
    private static string Reference(JobInput input)
    {
        var path = input.Package!;
        if (path.Reference is not null)
            return path.ToString();
        return (PackageFullName(input) ?? throw new JobException($"look: \"{input.VarPath}\" isn't named Creator.Package.Version.var, so it can't be referenced.")) + ":/" + path.Entry;
    }

    /// <summary>"Creator.Package.12" of the .var a package input was read from; null for a plain file.</summary>
    private static string? PackageFullName(JobInput input) =>
        input.VarPath is { } var && PackageName.TryParseFileName(Path.GetFileName(var), out var name, out _) ? name.FullName : null;

    private static string Extension(JobInput input) =>
        Path.GetExtension(input.Package is { } p ? p.EntryFileName : input.FilePath!).ToLowerInvariant();

    private static byte[] ReadAll(JobInput input)
    {
        using var stream = input.OpenRead();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static bool IsPng(byte[] bytes) => bytes.AsSpan().StartsWith(PngSignature);

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
