using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Packages;
using VarManager.Textures.Color;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex: the command-line harness for the Phase 2 texture algorithms (docs/phase2/SPEC.md).
/// Every algorithm is a job type: vmtex builds job files and runs them (texture rule 5).
/// </summary>
public static partial class Program
{
    /// <summary>Exit code for a bad command, a bad job or a failed read.</summary>
    public const int ExitError = 1;

    /// <summary>Exit code when a job would break a texture safety rule (write into an input folder or a .var, overwrite).</summary>
    public const int ExitRefused = 2;

    /// <summary>
    /// Exit code when vmtex convert finished but flagged its coverage (more than 0.01 % of a tile found
    /// no source), vmtex mesh compare found the mesh and the UV set differ, or vmtex mesh graft-compare
    /// found the graft mesh and the genitals template differ.
    /// </summary>
    public const int ExitFlagged = 3;

    private const string Usage = """
        vmtex - Var Manager texture tools

        Usage:
          vmtex info <input> [--packages <folder>]
                     size, channels, bit depth and mean Lab of an image
          vmtex run <job.json> [--packages <folder>]
                     run a job file; outputs get content-hash names, plus a copy of the job
          vmtex job new <type> <input>... --out <folder> [--seed <n>] [--param <name>=<value>]...
                        [--packages <folder>] [--save <job.json>]
                     write a job file (to stdout without --save); types: {types}
          vmtex resave <input>... --out <folder> [--16] [--packages <folder>]
                     run a resave job directly: each input saved again as PNG (8-bit, or 16-bit)
          vmtex mask generate --figure <Genesis2Female.dsf> --uv <UV set .dsf> --tile <face|torso|limbs>
                     [--mask <name>]... [--res 4096] [--rules <file>] [--cache <folder>]
                     [--store <folder> [--uvset <name>] [--look <name>]] --out <folder>
                     region masks from the 3D rules (all of the tile's masks without --mask), with the
                     store's painted masks applied on top
          vmtex mask mirror <mask.png> --figure <.dsf> --uv <.dsf> --tile <tile> [--mode add|replace|only]
                     [--from left|right] [--max-distance <cm>] [--cache <folder>] --out <folder>
                     mirror a mask to the other side of the body through the 3D surface
          vmtex mask combine <mask.png> <painted.png>... --op add|subtract|replace --out <folder>
                     apply hand-painted masks to a mask
          vmtex mask save <painted.png> --store <folder> --uvset <name> [--look <name>] [--rules <file>] --tile <tile>
                     --mask <name> --op add|subtract|replace
                     keep a painted mask in the store (per UV set, or per look); the old one becomes .bak
          vmtex uv-wire <figure.dsf> <uvset.dsf> [<genitalia.dsf> <genitalia-uvset.dsf>] --tile <name>
                        --out <folder> [--background <png>] [--resolution <n>] [--cache <folder>] [--no-seams]
                     UV wireframe and seam overlay of one tile (face, torso, limbs, genitals)
          vmtex convert <skin folder or images>... --route <g2f|v4|g3|g8|g81|g9> --daz <folder>... [--out <folder>]
                        [--res|--resolution 4096] [--cache <folder>] [--preset <material.duf>] [--map <map>[:<type>]=<file>]...
                        [--uvset <name or .dsf>] [--tiles face,torso,limbs] [--name <stem>] [--16] [--no-pad]
                        [--bump-strength <mm>] [--normal-convention auto|directx|opengl] [--no-nail-fix]
                        [--nail-smoothing <px>] [--eyes <eye map>] [eye options] [--names source|set] [--no-share]
                        [--save <job.json>] [--confirm]
                     convert a legacy DAZ skin into VaM's tiles (diffuse, and normal, bump, specular, gloss,
                     roughness maps when it has them; on g9 the nails read the fingertip's nail area,
                     --no-nail-fix leaves them as converted): prints which image is which map and type (preset,
                     then file names; --map chooses a file, an empty file means none, * converts every file
                     that fits, one output set each named <stem>_<suffix>), and
                     converts once you add --confirm (which needs --out); --daz names the DAZ files folder(s),
                     --save keeps the job. Each output is named after the file it was made from
                     (<file>_<hash>.png, _N, _S, _G, _R before the hash for the other map types; --names set names
                     them <stem>_<tile>_<type>_<hash>.png), and a map that several sets have in common is written
                     once (--no-share writes it for each set); <stem>_outputs_<hash>.json lists every set's files.
                     --eyes adds the skin's eye map, converted into VaM's eye layout
                     (<eye map>_<hash>.png, 2048 px). Eye options: --eye-res <px>, --no-sclera (the iris
                     half only), --sclera <file>=on|off (one eye map), --sclera-fill neutral|transparent (what the
                     sclera half is then), --sclera-color #rrggbb. Exit codes: 0 done (or assignment printed),
                     1 error or the assignment needs your input, 2 refused, 3 converted but coverage FLAGGED
          vmtex convert-set <folder, .var or image>... --route <g2f|v4|g3|g8|g81|g9> --daz <folder>... [--out <folder>]
                        [--class <file>=<class>]... [the convert options: --res, --cache, --uvset, --tiles, --name, --16,
                        --no-pad, --bump-strength, --normal-convention, --no-nail-fix, --nail-smoothing, --names, --no-share, the
                        eye options]
                        [--makeup-threshold <dE>] [--makeup-close <px>] [--makeup-feather <px>] [--no-makeup-detail]
                        [--lip-alpha lips|rectangle] [--lip-dilate <px>] [--lip-feather <px>] [--lip-slot detail|decal]
                        [--no-lip-detail]
                        [--save <job.json>] [--confirm]
                     convert a whole texture set in one job (T11-13): every image is classed by its name, then its
                     layout (diffuse:<map>, makeup:<map>, lips:<map>, normal:, bump:, specular:, gloss:, roughness:<map>,
                     eyes, skip); --class corrects one. The plain maps convert as one set; each make-up face and lip
                     map converts on its own, named after its file; each eye map converts into VaM's eye layout,
                     named after its file (eye socket from the set's head or face map). Several plain heads named for
                     different characters convert into a base set each, sharing the other maps. Prints the classes and
                     output sets, converts with --confirm, and writes <name>_set_<hash>.txt listing every file with its
                     class and result. Each make-up face also gets a detail map for VaM's face Detail slot
                     (<make-up>_face_detail_<hash>.png, RGBA: alpha where it differs from the plain face by more
                     than --makeup-threshold dE, default 5; closed --makeup-close px, default 6; feathered
                     --makeup-feather px, default 12, both at 4096); --no-makeup-detail writes none. Each lip map
                     also gets a detail map (<lip>_face_detail_<hash>.png, RGBA; --lip-slot decal names it _face_decal_):
                     alpha from VaM's Lips surface, full strength to --lip-dilate px past its edge (default -4: inside
                     it) then feathered --lip-feather px (default 8, both at 4096), or with --lip-alpha rectangle all of
                     the lip map's rectangle, feathered;
                     it fades out before the rectangle's edge. --no-lip-detail writes none. Exit codes as vmtex convert
          vmtex eyes-radial <eye image, folder or .var>... --out <folder> [--daz <folder>...] [--circles <px,py,pr,ix,iy,ir>[;...]]
                        [--eye-res <px>] [--sclera-fill neutral|transparent] [--sclera-color #rrggbb] [--16] [--cache <folder>]
                        [--save <job.json>] [--confirm]
                     eye maps no route knows (a loose iris image, two irises side by side, any layout; T11-12): finds
                     each iris and pupil as circles in the first image (or takes --circles, texels: pupil x,y,r then
                     iris x,y,r, eyes split by ';') and prints them; without --confirm writes only the circles drawn on
                     each image (<file>_eyes_circles_<hash>.png) to check. With --confirm (and --daz, the G2F Starter
                     Essentials) every image of the pack is mapped radially into VaM's iris discs with those circles:
                     <file>_eyes_D_<hash>.png (2048 px), a review sheet and a report; the sclera half is a plain neutral
                     sclera (or transparent)
          vmtex clean <figure.dsf> <uvset.dsf> <image>... --roles diffuse,normal,..,fix,hair,hairArea,protect --tile <face|torso|limbs>
                      --out <folder> [--detect-only] [--disable <id>,<id>] [--seed <n>] [--param <name>=<value>]...
                      [--rules <file>] [--cache <folder>] [--save <job.json>]
                     clean blemishes, pubic hair and the user's fix masks on every map of a tile together;
                     protect masks are never changed. --detect-only writes the candidate list and overlay
                     only; --disable switches candidates off by id; --param blemish.deltaL=5 sets a value
                     in the blemish (or pubic) detection object; hair is filled strand by strand inside the
                     detected hair and hairArea masks (--param hairFill=region fills them whole), and the
                     vulva zone and pink mucosa are kept unless a fix or hair mask covers them
          vmtex clean <genitals template.png> <image>... --tile genitals --female-base <VaM's FemaleBase folder>
                      --roles diffuse,normal,..,torso,fix,hair,hairArea,protect --out <folder> [as above]
                     the same on a genitals map (T7-8): no DAZ figure; the layout comes from the genitals UV template
                     and VaM's torsoD.jpg and genitalsD.png. The optional torso is the look's torso diffuse: read only,
                     so hair crossing the border is found on both sides and the step there is measured. Labia, inner
                     skin and anus are kept unless a fix or hair mask covers them
          vmtex sheet relit <normal> [<diffuse>] [--out <folder>] [--param <name>=<value>]...
          vmtex sheet compare <before> <after> [--param map=normal] [--out <folder>] ...
          vmtex sheet compare <before diffuse> <after diffuse> <before normal> <after normal> ...
          vmtex sheet uv <image> <uv.json> [--out <folder>] ...
                     write a review sheet PNG (default folder out/review/sheet); params: convention,
                     cell, elevation, maxDeltaE, maxAngle; regions only in a job file
          vmtex mesh compare <meshdump.json> --figure <Genesis2Female.dsf> --uv <UV set .dsf> [--out <folder>]
                        [--max-position <cm>] [--max-uv <uv>] [--save <job.json>]
                     optional (T2-5): check a mesh dump from the VaM plugin (meshdump-<uvset>.json in
                     <VaM>\Saves\PluginData\VarManager) against a .dsf UV set; prints the largest position and UV
                     differences (report also in --out, default out/review/mesh). Exit code 3 when they differ
          vmtex mesh graft-compare <meshdump-graft-<uvset>.json> --template <G2F GENS (defaultmat).png>
                        [--out <folder>] [--param <name>=<value>]... [--save <job.json>]
                     optional (T11-8e): compare the genitals graft mesh from the plugin's "Dump genitals graft
                     mesh" with the template's graft islands; writes the report and a review sheet to --out
                     (default out/review/T11-8e). Params: material, tolerance, maxDifference, sheet. Exit code 3
                     when they differ
          vmtex genitals masks --template <G2F GENS (defaultmat).png> --out <folder>
                        [--vam <VaM folder> | --female-base <FemaleBase folder> | --data <VarManagerData>]
                        [--res 4096] [--cache <folder>] [--no-sheet] [--param <name>=<value>]... [--save <job.json>]
                     the genitals tile's graft, inner, ring and opening-zone masks (T11-8a) from the template
                     and VaM's FemaleBase torsoD.jpg and genitalsD.png (read in place), plus a report and the
                     mask review sheet; the cache defaults to <data>\TextureCache; --save keeps the job with
                     paths relative to its folder
          vmtex genitals donors --template <G2F GENS (defaultmat).png> [--vam <VaM folder>] [--data <VarManagerData>]
                        [--add <file or folder>]... [--default <donor key>] [--cache <folder>] [--out <folder>]
                     list and check the genitals donors (T11-8b): VaM's FemaleBase, the texture-set index and added
                     donors of --data, and --add; --out writes the list as a sheet (genital-donors.png) and report
          vmtex genitals tile --template <G2F GENS (defaultmat).png> --torso <torso diffuse> [--torso-s <file>]
                        [--torso-g <file>] [--torso-n <file>] [--vam <VaM folder>] [--data <VarManagerData>]
                        [--donor <donor key>] [--add <file or folder>]... [--cache <folder>] [--name <stem>]
                        [--param <name>=<value>]... --out <folder> [--save <job.json>]
                     build the genitals tile (T11-8c) from a torso set and a donor: the torso copied, the donor's
                     opening zone and inner islands pasted, the diffuse tone-matched; writes <name>_D/S/G/N, a
                     report and the review sheet. The donor is --donor, else the default in --data's settings,
                     else VaM's FemaleBase (see vmtex genitals donors for the keys)
          vmtex merge-layers <bottom layer> <layer>... <top layer> --out <folder> [--name <stem>] [--res <px>] [--16]
                        [--no-sheet] [--packages <folder>] [--save <job.json>]
                     merge RGBA layers on the face layout (lip detail map, make-up detail map, decal) into one face
                     detail map, <stem>_face_detail_<hash>.png (default stem merged), straight-alpha "over" in the
                     order given, the last on top; a layer without alpha is opaque. Layers of another size are
                     resampled to the largest (or --res); writes <stem>_merge_<hash>.json (kind, layers in order)
                     and a review sheet
          vmtex look <job.json> --data <VarManagerData> [--stage [--force]] [--vam <VaM folder>] [--packages <folder>]
                     [--out <folder>] [--dev-out <folder>]
                     run a look job (job new look <preset or scene> <map>... --param creator=.. --param look=..
                     --param slots=torsoDiffuse,..) into the staging folder (default <data>\TextureStaging\looks\
                     <creator>\<look>; --out must be under it, or under --dev-out when given); --stage stages the
                     copies into VaM in <data>\pending.json, refused while Var Manager runs (--force overrides).
                     VaM folder and AddonPackages come from <data>\settings.json unless given
          vmtex preview <skin preset .vap> --figure <Genesis2Female.dsf> --uv <UV set .dsf> [--vam <VaM folder>]
                        [--packages <folder>] [--view body|face|torso] [--yaw <deg>] [--pitch <deg>] [--size 720x960]
                        [--supersample 2] [--out <folder>]
                     render a skin preset with the Skin Builder's approximate preview (T13-5) to
                     preview_<preset>_<view>_<hash>.png (default folder out/review/preview); slot URLs relative
                     to VaM are read from --vam, package references from --packages

          vmtex swatch <face diffuse> (--figure <Genesis2Female.dsf> --uv <UV set .dsf> | --region x,y,w,h) --out <folder>
                       [--skin-color h,s,v|#rrggbb | --preset <skin .vap>] [--contents <contents.json>] [--item <kind>=<variant>]...
                       [--color #rrggbb] [--data <VarManagerData>] [--cache <folder>] [--margin 0.04] [--size 512]
                       [--text-size 50] [--name <stem>] [--packages <folder>] [--save <job.json>]
                     a skin preset's thumbnail (T13-6): a square JPEG of the face around the eyes, nose and mouth
                     (found on the UV set's face tile, or --region as fractions of the tile) tinted by the Skin Color,
                     with one line per non-zero pack count bottom right (kinds lips, makeup, eyes; one count per
                     variant). The counts' colour is --color, else the one in --data's settings, else #FFD400
        An input is a plain file, a package entry (C:\path\Creator.Package.12.var:/Custom/...) or a
        VaM reference (Creator.Package.12:/Custom/...), looked up recursively in --packages.
        Outputs never go into an input's folder or a .var (exit code 2 when refused).
        """;

    public static int Main(string[] args)
    {
        try
        {
            var command = args.FirstOrDefault()?.ToLowerInvariant();
            var options = Options.Parse(args.Skip(1));
            return command switch
            {
                "info" when options.Positional.Count == 1 => Info(options),
                "run" when options.Positional.Count == 1 => Run(options),
                "job" when options.Positional.Count >= 2 && options.Positional[0].Equals("new", StringComparison.OrdinalIgnoreCase) => NewJob(options),
                "resave" when options.Positional.Count >= 1 => Resave(options),
                "mask" when options.Positional.Count >= 1 => Mask(options),
                "uv-wire" when options.Positional.Count >= 2 => UvWire(options),
                "sheet" when options.Positional.Count >= 2 => Sheet(options),
                "convert" when options.Positional.Count >= 1 => ConvertSkin(options),
                "convert-set" when options.Positional.Count >= 1 => ConvertSet(options),
                "eyes-radial" when options.Positional.Count >= 1 => EyesRadial(options),
                "look" when options.Positional.Count == 1 => Look(options),
                "swatch" when options.Positional.Count == 1 => Swatch(options),
                "clean" when options.Positional.Count >= (options.Value("--tile")?.Equals("genitals", StringComparison.OrdinalIgnoreCase) == true ? 2 : 3) => Clean(options),
                "genitals" when options.Positional.Count == 1 && options.Positional[0].Equals("masks", StringComparison.OrdinalIgnoreCase) => GenitalMasks(options),
                "genitals" when options.Positional.Count == 1 && options.Positional[0].Equals("donors", StringComparison.OrdinalIgnoreCase) => GenitalDonors(options),
                "genitals" when options.Positional.Count == 1 && options.Positional[0].Equals("tile", StringComparison.OrdinalIgnoreCase) => GenitalsTile(options),
                "merge-layers" when options.Positional.Count >= 1 => MergeLayers(options),
                "mesh" when options.Positional.Count == 2 && options.Positional[0].Equals("compare", StringComparison.OrdinalIgnoreCase) => MeshCompare(options),
                "preview" when options.Positional.Count == 1 => SkinPreview(options),
                "mesh" when options.Positional.Count == 2 && options.Positional[0].Equals("graft-compare", StringComparison.OrdinalIgnoreCase) => GraftCompare(options),
                _ => Fail(Usage.Replace("{types}", string.Join(", ", JobRegistry.CreateDefault().Types))),
            };
        }
        catch (JobRefusedException ex)
        {
            return Fail("vmtex: refused: " + ex.Message, ExitRefused);
        }
        catch (Exception ex) when (ex is JobException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException
            or InvalidOperationException or InvalidDataException or JsonException or System.Runtime.InteropServices.COMException or FileFormatException)
        {
            return Fail("vmtex: " + ex.Message);
        }
    }

    private static int Info(Options options)
    {
        var input = JobInput.Resolve(options.Positional[0], Environment.CurrentDirectory, options.FullPath("--packages"));
        var loaded = input.LoadImage();
        var image = loaded.Image;
        Console.WriteLine($"{input.Name}: {image.Width}x{image.Height}, {image.Channels} channel(s), {loaded.BitDepth}-bit{(loaded.HasAlpha ? ", alpha" : "")}");
        if (image.Channels >= 3)
        {
            var lab = ColorSpace.SrgbToLab(image);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"mean Lab: L {lab[0].Average():0.00}, a {lab[1].Average():0.00}, b {lab[2].Average():0.00}"));
        }
        else
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"mean value: {image[0].Average():0.0000}"));
        }
        return 0;
    }

    private static int Run(Options options) =>
        Report(JobRunner.RunFile(options.Positional[0], options.FullPath("--packages")));

    private static int NewJob(Options options)
    {
        var job = BuildJob(options.Positional[1], options.Positional.Skip(2), options);
        if (options.Value("--save") is { } save)
        {
            if (File.Exists(save))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(save);
            Console.WriteLine($"wrote {save}");
        }
        else
        {
            Console.WriteLine(job.ToJson());
        }
        return 0;
    }

    private static int Resave(Options options)
    {
        var job = BuildJob(ResaveJob.TypeName, options.Positional, options);
        if (options.Has("--16"))
            job.Parameters["bitDepth"] = 16;
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
    }

    /// <summary>
    /// vmtex clean: builds a "clean" job (SPEC 8, T7-4) from the inputs and options and runs it.
    /// A parameter written <c>blemish.deltaL=5</c> goes into the nested <c>blemish</c> object.
    /// </summary>
    private static int Clean(Options options)
    {
        var job = BuildJob(Textures.Cleanup.CleanJob.TypeName, options.Positional, options);
        foreach (var name in job.Parameters.Select(kv => kv.Key).Where(k => k.Contains('.')).ToList())
        {
            var value = job.Parameters[name];
            job.Parameters.Remove(name);
            var dot = name.IndexOf('.');
            var (outer, inner) = (name[..dot], name[(dot + 1)..]);
            if (outer.Length == 0 || inner.Length == 0 || inner.Contains('.'))
                throw new JobException($"--param {name}: write a nested value as object.name=value, such as blemish.deltaL=5.");
            if (job.Parameters[outer] is not JsonObject nested)
            {
                if (job.Parameters[outer] is not null)
                    throw new JobException($"--param {name}: \"{outer}\" is already set to a plain value.");
                job.Parameters[outer] = nested = new JsonObject();
            }
            nested[inner] = value?.DeepClone();
        }
        foreach (var (option, parameter) in new[] { ("--tile", "tile"), ("--roles", "roles"), ("--disable", "disable") })
        {
            if (options.Value(option) is { } value)
                job.Parameters[parameter] = value;
        }
        foreach (var (option, parameter) in new[] { ("--rules", "rules"), ("--cache", "cache"), ("--female-base", "femaleBase") })
        {
            if (options.FullPath(option) is { } value)
                job.Parameters[parameter] = value;
        }
        if (options.Has("--detect-only"))
            job.Parameters["detectOnly"] = true;
        if (options.Value("--save") is { } save)
        {
            if (File.Exists(save))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(save);
            Console.WriteLine($"wrote {save}");
        }
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
    }

    /// <summary>vmtex mask generate|mirror|combine: builds the mask job (logic in VarManager.Textures.Masks) and runs it.</summary>
    private static int Mask(Options options)
    {
        var sub = options.Positional[0].ToLowerInvariant();
        var rest = options.Positional.Skip(1);
        if (sub == "save")
            return SaveMask(options);
        var (type, inputs) = sub switch
        {
            "generate" or "mirror" => (sub == "generate" ? GenerateMaskJob.TypeName : MirrorMaskJob.TypeName, MaskSources(options).Concat(rest)),
            "combine" => (CombineMaskJob.TypeName, rest),
            _ => throw new JobException($"vmtex mask {sub}: use generate, mirror, combine or save."),
        };
        var job = BuildJob(type, inputs, options);
        foreach (var (option, parameter) in new[] { ("--tile", "tile"), ("--mode", "mode"), ("--from", "from"), ("--op", "op"), ("--look", "look"), ("--uvset", "uvSet") })
        {
            if (options.Value(option) is { } value)
                job.Parameters[parameter] = value;
        }
        foreach (var (option, parameter) in new[] { ("--rules", "rules"), ("--cache", "cache"), ("--store", "store") })
        {
            if (options.FullPath(option) is { } value)
                job.Parameters[parameter] = value;
        }
        if (options.Values("--mask").Any())
            job.Parameters["masks"] = string.Join(",", options.Values("--mask"));
        if (options.Value("--res") is { } res)
            job.Parameters["resolution"] = ParamValue(res);
        if (options.Value("--max-distance") is { } maxDistance)
            job.Parameters["maxDistance"] = ParamValue(maxDistance);
        if (type == GenerateMaskJob.TypeName && options.Value("--tile") is { } tile)
        {
            foreach (var note in MaskSourceFiles.Notes(tile))
                Console.WriteLine("note: " + note);
        }
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
    }

    /// <summary>
    /// vmtex mask save: keeps a painted PNG in the painted mask store (the user's data in app data;
    /// SPEC 4.3). Not a job: it stores the user's painting, it doesn't compute an output.
    /// </summary>
    private static int SaveMask(Options options)
    {
        if (options.Positional.Count != 2)
            throw new JobException("vmtex mask save: give one painted PNG.");
        string Required(string option) => options.Value(option) ?? throw new JobException($"vmtex mask save: give {option}.");
        var store = new ManualMaskStore(options.FullPath("--store") ?? throw new JobException("vmtex mask save: give --store."));
        var tile = Required("--tile");
        var mask = Required("--mask");
        MaskRule rule;
        int side;
        try
        {
            var rules = options.FullPath("--rules") is { } rulesPath ? MaskRuleSet.Load(rulesPath) : MaskRuleSet.Default;
            rule = rules.Find(mask, out side);
        }
        catch (Exception e) when (e is KeyNotFoundException or FormatException)
        {
            throw new JobException("vmtex mask save: " + e.Message, e);
        }
        if (rule.Sided && side == 0)
            throw new JobException($"vmtex mask save: {rule.Name} has a left and a right half: use {rule.Name}_L or {rule.Name}_R.");
        if (!rule.Tiles.Contains(tile, StringComparer.OrdinalIgnoreCase))
            throw new JobException($"vmtex mask save: mask {mask} is on the {string.Join(" and ", rule.Tiles)} tile, not {tile}.");
        var op = ManualMasks.ParseOp(Required("--op"));
        var uvSet = Required("--uvset");
        var input = JobInput.Resolve(options.Positional[1], Environment.CurrentDirectory, options.FullPath("--packages"));
        if (input.ProtectedFolders.Any(f => OutputGuard.IsInside(store.Folder, f) || OutputGuard.IsInside(f, store.Folder)))
            throw new JobRefusedException($"The store {store.Folder} overlaps the painting's folder; keep the store in app data, apart from the files it's made from.");
        var image = input.LoadImage().Image;
        if (image.Width != image.Height)
            throw new JobException($"vmtex mask save: the painting is {image.Width}x{image.Height}; a tile mask is square.");
        if (image.Width is < 16 or > 16384)
            throw new JobException($"vmtex mask save: the painting is {image.Width} px; a tile is 16 to 16384.");
        var plane = ManualMasks.ToPlane(image, image.Width);
        var stored = store.Save(uvSet, options.Value("--look"), tile, mask, op, PlanarImage.FromPlanes(image.Width, image.Height, plane));
        Console.WriteLine($"stored {stored.Path}");
        return 0;
    }

    /// <summary>The figure and UV set .dsf files, checked first so a missing one is named clearly.</summary>
    private static string[] MaskSources(Options options)
    {
        var figure = options.FullPath("--figure") ?? throw new JobException("Give the figure with --figure: " + MaskSourceFiles.FigureDescription + ".");
        var uv = options.FullPath("--uv") ?? throw new JobException("Give the UV set with --uv: " + MaskSourceFiles.UvSetDescription + ".");
        MaskSourceFiles.Require(figure, MaskSourceFiles.FigureDescription);
        MaskSourceFiles.Require(uv, MaskSourceFiles.UvSetDescription);
        return [figure, uv];
    }

    private static int UvWire(Options options)
    {
        var inputs = options.Positional.Concat(options.Values("--background"));
        var job = BuildJob(UvWireJob.TypeName, inputs, options);
        job.Parameters["tile"] = options.Value("--tile") ?? throw new JobException("Give a tile with --tile (face, torso, limbs or genitals).");
        if (options.Value("--resolution") is { } resolution)
            job.Parameters["resolution"] = ParamValue(resolution);
        if (options.FullPath("--cache") is { } cache)
            job.Parameters["cache"] = cache;
        if (options.Has("--no-seams"))
            job.Parameters["seams"] = false;
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
    }

    /// <summary>
    /// vmtex convert: assigns the skin's images to the route's maps (T11-5: a preset, file names, the
    /// user's --map choices), prints the assignment, and with --confirm builds the convert job and runs it.
    /// </summary>
    private static int ConvertSkin(Options options)
    {
        var routeId = options.Value("--route") ?? throw new JobException("vmtex convert: give the route with --route (g2f, v4, g3, g8, g81 or g9).");
        if (string.Equals(routeId, "g8", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("note: Genesis 8 skins use the g3 route (G3 and G8 share one UV layout).");
            routeId = "g3";
        }
        var table = RouteRegistry.TilesFor(routeId)
            ?? throw new JobException($"vmtex convert: unknown route {routeId}. Routes: {string.Join(", ", RouteRegistry.TileTables.Select(t => t.RouteId))}, g8.");
        var dazRoots = options.Values("--daz").Select(Path.GetFullPath).ToList();
        if (dazRoots.Count == 0)
            throw new JobException("vmtex convert: give the folder(s) with the DAZ files with --daz (the drop-in folder, your DAZ library).");

        var overrides = options.Values("--map").Select(text =>
        {
            SourceMapOverride o;
            try
            {
                o = SourceMapOverride.Parse(text);
            }
            catch (FormatException e)
            {
                throw new JobException("vmtex convert: --map " + e.Message, e);
            }
            return o.File is null or ConvertVariants.All ? o : o with { File = Path.GetFullPath(o.File) };
        }).ToList();
        // --map face=* (T11-10): convert every file that fits that map and type, one output set each.
        var convertAll = overrides.Where(o => o.File == ConvertVariants.All).ToList();
        overrides.RemoveAll(o => o.File == ConvertVariants.All);
        var assignOptions = new SourceMapOptions
        {
            Preset = options.FullPath("--preset") is { } preset ? DufMaterialPreset.Load(preset) : null,
            LibraryRoots = dazRoots,
            Overrides = overrides,
        };

        var given = options.Positional.Select(Path.GetFullPath).ToList();
        SourceMapAssignment assignment;
        if (given.Count == 1 && Directory.Exists(given[0]))
        {
            assignment = SourceMapAssigner.AssignFolder(table, given[0], assignOptions);
        }
        else
        {
            var files = new List<string>();
            foreach (var path in given)
            {
                if (Directory.Exists(path))
                    files.AddRange(Directory.EnumerateFiles(path));
                else if (File.Exists(path))
                    files.Add(path);
                else
                    throw new JobException($"vmtex convert: \"{path}\" doesn't exist.");
            }
            assignment = SourceMapAssigner.Assign(table, files, assignOptions);
        }

        Console.Write(assignment.Describe());
        var slots = new List<VariantSlot>();
        foreach (var all in convertAll)
        {
            var map = table.MapNames.FirstOrDefault(m => string.Equals(m, all.Map, StringComparison.OrdinalIgnoreCase))
                ?? throw new JobException($"vmtex convert: --map {all.Map}={ConvertVariants.All}: this route has no {all.Map} map; its maps are {string.Join(", ", table.MapNames)}.");
            var issue = assignment.Issues.FirstOrDefault(i => i.Kind == AssignmentIssueKind.Ambiguous && i.Type == all.Type
                && string.Equals(i.Map, map, StringComparison.OrdinalIgnoreCase));
            var files = issue?.Candidates.Where(File.Exists).ToList() ?? [];
            if (files.Count >= 2)
                slots.Add(new VariantSlot(map, all.Type, files));
            else if (assignment.FileFor(map, all.Type) is not null || files.Count == 1)
                Console.WriteLine($"note: --map {map}:{SkinMaps.Name(all.Type)}={ConvertVariants.All}: only one file fits, so there is nothing to convert all of.");
            else
                throw new JobException($"vmtex convert: --map {map}:{SkinMaps.Name(all.Type)}={ConvertVariants.All}: no file fits the {SkinMaps.Name(all.Type)} {map} map.");
        }
        // Specular, gloss and roughness need an image for every converted map: a "convert all" of one of
        // them where another map has none is left out with a note, like any partial scalar type.
        var chosenAll = slots.ToList();
        var diffuseMaps = table.MapNames.Where(m => assignment.FileFor(m, MapType.Diffuse) is not null || chosenAll.Any(s => s.Type == MapType.Diffuse && s.Map == m)).ToList();
        foreach (var slot in chosenAll.Where(s => SkinMaps.IsScalar(s.Type)))
        {
            var lacking = diffuseMaps.Where(m => assignment.FileFor(m, slot.Type) is null && !chosenAll.Any(s => s.Type == slot.Type && s.Map == m)).ToList();
            if (lacking.Count == 0)
                continue;
            Console.WriteLine($"note: --map {slot.Map}:{SkinMaps.Name(slot.Type)}={ConvertVariants.All}: no {SkinMaps.Name(slot.Type)} map for {string.Join(", ", lacking)}, "
                + $"so the {SkinMaps.Name(slot.Type)} maps are not converted.");
            slots.Remove(slot);
        }
        var plan = ConvertVariants.Plan(slots);
        if (plan.Problem is { } problem)
            throw new JobException("vmtex convert: " + problem);
        var allKeys = slots.Select(s => (s.Map, s.Type)).ToHashSet();
        var ready = !assignment.Issues.Any(i => i.Blocking && !(i.Kind == AssignmentIssueKind.Ambiguous && i.Map is not null && i.Type is { } t
            && chosenAll.Any(s => string.Equals(s.Map, i.Map, StringComparison.OrdinalIgnoreCase) && s.Type == t)));
        if (plan.Variants.Count > 0)
            Console.WriteLine(plan.Describe(options.Value("--name") ?? "converted"));
        var inputs = ConvertInputs(table, assignment, allKeys);
        if (!ready)
            throw new JobException("vmtex convert: the assignment needs your input (ERROR lines above). Choose a file with --map <map>=<file> "
                + "(or <map>:<type>=<file>), convert every file that fits with --map <map>=*, or give the skin's material preset with --preset.");
        var variants = ConvertVariants.AddTo(inputs, plan);
        // T11-11: --eyes <file> adds an eye map, converted on its own into VaM's eye layout.
        if (options.Values("--eyes").ToList() is { Count: > 0 } eyeFiles)
        {
            if (eyeFiles.Count > 1)
                throw new JobException("vmtex convert: one --eyes per job; convert several eye maps with vmtex convert-set.");
            var eyeFile = Path.GetFullPath(eyeFiles[0]);
            if (!File.Exists(eyeFile))
                throw new JobException($"vmtex convert: --eyes \"{eyeFile}\" doesn't exist.");
            if (table.Eyes is null)
                throw new JobException($"vmtex convert: route {table.RouteId} has no eye surfaces.");
            inputs.Add((ConvertJob.EyeMap, MapType.Diffuse, eyeFile));
            if (variants is not null)
                variants += ",";
            Console.WriteLine($"eye map: {eyeFile} (into VaM's eye layout{(options.Has("--no-sclera") ? ", iris half only" : "")})");
        }

        if (!options.Has("--confirm") && !options.Has("--save"))
        {
            // A dry run: the assignment is all the user asked to see; no output folder needed.
            Console.WriteLine("Check the assignment above, then run again with --out <folder> --confirm to convert.");
            return 0;
        }

        var job = BuildJob(ConvertJob.TypeName, inputs.Select(i => i.File), options);
        job.Parameters["route"] = table.RouteId;
        job.Parameters["maps"] = string.Join(",", inputs.Select(i => i.Map));
        if (inputs.Any(i => i.Type != MapType.Diffuse))
            job.Parameters["types"] = string.Join(",", inputs.Select(i => SkinMaps.Name(i.Type)));
        if (variants is not null)
            job.Parameters["variants"] = variants;
        if (options.Value("--bump-strength") is { } bump)
            job.Parameters["bumpStrength"] = ParamValue(bump);
        if (options.Value("--normal-convention") is { } convention)
            job.Parameters["normalConvention"] = convention;
        job.Parameters["daz"] = string.Join(";", dazRoots);
        if ((options.Value("--resolution") ?? options.Value("--res")) is { } res)
            job.Parameters["resolution"] = ParamValue(res);
        if (options.FullPath("--cache") is { } cache)
            job.Parameters["cache"] = cache;
        if (options.Value("--uvset") is { } uvSet)
            job.Parameters["uvSet"] = uvSet.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(uvSet) : uvSet;
        if (options.Value("--tiles") is { } tiles)
            job.Parameters["tiles"] = tiles;
        if (options.Value("--name") is { } name)
            job.Parameters["name"] = name;
        if (options.Has("--16"))
            job.Parameters["bitDepth"] = 16;
        if (options.Has("--no-pad"))
            job.Parameters["padSource"] = false;
        if (options.Has("--no-nail-fix"))
            job.Parameters["nailFix"] = false;
        if (options.Value("--nail-smoothing") is { } smoothing)
            job.Parameters["nailSmoothing"] = ParamValue(smoothing);
        OutputParameters(job, options);
        EyeParameters(job, options, inputs.Select(i => i.File).ToList());

        if (options.Value("--save") is { } save)
        {
            if (File.Exists(save))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(save);
            Console.WriteLine($"wrote {save}");
        }
        if (!options.Has("--confirm"))
        {
            Console.WriteLine("Check the assignment above, then run again with --confirm to convert (or vmtex run the saved job).");
            return 0;
        }

        var result = JobRunner.Run(job, Environment.CurrentDirectory);
        Report(result);
        // The job's coverage reports: one per output set, and the eye map's.
        var flagged = false;
        foreach (var report in result.Files.Where(f => f.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
        {
            var text = File.ReadAllText(report.Path);
            Console.Write(text);
            flagged |= ReportFlagged(text);
        }
        if (flagged)
            return Fail("vmtex convert: converted, but coverage is FLAGGED (see the report above); check the review sheet.", ExitFlagged);
        return 0;
    }

    /// <summary>
    /// How vmtex convert and convert-set name and share the outputs (T11-10): after the source files, and a
    /// map several sets have in common once, unless <c>--names set</c> or <c>--no-share</c> says otherwise.
    /// Both are written into the job, whose own defaults stay what they were.
    /// </summary>
    private static void OutputParameters(JobFile job, Options options)
    {
        var names = (options.Value("--names") ?? ConvertJob.NamesSource).Trim().ToLowerInvariant();
        if (names is not (ConvertJob.NamesSource or ConvertJob.NamesSet))
            throw new JobException($"--names is {ConvertJob.NamesSource} or {ConvertJob.NamesSet}, not {names}.");
        job.Parameters["names"] = names;
        job.Parameters["shareMaps"] = !options.Has("--no-share");
    }

    /// <summary>
    /// The eye map options (T11-11) of vmtex convert and convert-set: --eye-res, --no-sclera,
    /// --sclera-fill neutral|transparent, --sclera-color #rrggbb, and --sclera &lt;file&gt;=on|off per eye map.
    /// </summary>
    private static void EyeParameters(JobFile job, Options options, IReadOnlyList<string> inputs)
    {
        if (options.Value("--eye-res") is { } eyeRes)
            job.Parameters["eyeResolution"] = ParamValue(eyeRes);
        if (options.Has("--no-sclera"))
            job.Parameters["convertSclera"] = false;
        if (options.Value("--sclera-fill") is { } fill)
            job.Parameters["scleraFill"] = fill;
        if (options.Value("--sclera-color") is { } color)
            job.Parameters["scleraColor"] = color;
        var perInput = new string[inputs.Count];
        foreach (var text in options.Values("--sclera"))
        {
            var equals = text.LastIndexOf('=');
            var value = equals <= 0 ? "" : text[(equals + 1)..].Trim().ToLowerInvariant();
            if (value is not ("on" or "off"))
                throw new JobException($"--sclera {text}: write it as <file>=on or <file>=off.");
            var file = text[..equals].Trim().Trim('"');
            var matches = Enumerable.Range(0, inputs.Count).Where(i => string.Equals(inputs[i], file, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(inputs[i].Replace('/', '\\')), file, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(inputs[i].Replace('/', '\\')), file, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1)
                throw new JobException(matches.Count == 0 ? $"--sclera {text}: no input is called {file}." : $"--sclera {text}: {matches.Count} inputs are called {file}; give the full path.");
            perInput[matches[0]] = value;
        }
        if (perInput.Any(v => v is not null))
            job.Parameters["sclera"] = string.Join(",", perInput.Select(v => v ?? ""));
    }

    /// <summary>
    /// The files to convert, in a fixed order: the diffuse of every map, then each other type the
    /// assignment holds. Specular, gloss and roughness only when every map has one (they have no
    /// neutral value); normal and bump maps for the maps that have them (the rest read as flat).
    /// </summary>
    /// <param name="convertAll">The map and type slots converted all (T11-10): their files are added with the variants, but count as there.</param>
    private static List<(string Map, MapType Type, string File)> ConvertInputs(TileTable table, SourceMapAssignment assignment,
        IReadOnlySet<(string Map, MapType Type)> convertAll)
    {
        var inputs = new List<(string Map, MapType Type, string File)>();
        foreach (var type in new[] { MapType.Diffuse, MapType.Normal, MapType.Bump, MapType.Specular, MapType.Gloss, MapType.Roughness })
        {
            var files = table.MapNames.Select(m => (Map: m, File: assignment.FileFor(m, type))).ToList();
            var given = files.Where(f => f.File is not null).ToList();
            if (type == MapType.Diffuse || given.Count == 0)
            {
                inputs.AddRange(given.Select(f => (f.Map, type, f.File!)));
                continue;
            }
            // A map without a diffuse image isn't converted (T11-10), so it needs no other type either.
            var lacking = files.Where(f => f.File is null && !convertAll.Contains((f.Map, type))
                && (assignment.FileFor(f.Map, MapType.Diffuse) is not null || convertAll.Contains((f.Map, MapType.Diffuse)))).Select(f => f.Map).ToList();
            if (lacking.Count > 0 && SkinMaps.IsScalar(type))
            {
                Console.WriteLine($"note: no {SkinMaps.Name(type)} map for {string.Join(", ", lacking)}, so the {SkinMaps.Name(type)} maps are not converted. "
                    + $"Add the missing ones with --map <map>:{SkinMaps.Name(type)}=<file>.");
                continue;
            }
            if (lacking.Count > 0)
                Console.WriteLine($"note: no {SkinMaps.Name(type)} map for {string.Join(", ", lacking)}; those areas get a flat normal.");
            inputs.AddRange(given.Select(f => (f.Map, type, f.File!)));
        }
        return inputs;
    }

    /// <summary>True when a convert job's report flags its coverage (a line starting with <see cref="ConvertJob.FlaggedLine"/>).</summary>
    public static bool ReportFlagged(string report) =>
        report.Split('\n').Any(line => line.StartsWith(ConvertJob.FlaggedLine, StringComparison.Ordinal));

    /// <summary>
    /// vmtex mesh compare (T2-5, optional): builds a mesh-compare job from the plugin's mesh dump and
    /// the figure and UV set .dsf files, runs it and prints the report. Exit code 3 when they differ.
    /// </summary>
    private static int MeshCompare(Options options)
    {
        var output = options.FullPath("--out") ?? Path.GetFullPath(Path.Combine("out", "review", "mesh"));
        var job = BuildJob(MeshCompareJob.TypeName, [options.Positional[1], .. MaskSources(options)], options, output);
        if (options.Value("--max-position") is { } maxPosition)
            job.Parameters["maxPosition"] = ParamValue(maxPosition);
        if (options.Value("--max-uv") is { } maxUv)
            job.Parameters["maxUv"] = ParamValue(maxUv);
        if (options.Value("--save") is { } save)
        {
            if (File.Exists(save))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(save);
            Console.WriteLine($"wrote {save}");
        }
        var result = JobRunner.Run(job, Environment.CurrentDirectory);
        Report(result);
        var report = result.Files.First(f => f.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        var text = File.ReadAllText(report.Path);
        Console.Write(text);
        return text.Contains(MeshDumpComparison.DifferentLine, StringComparison.Ordinal) ? ExitFlagged : 0;
    }

    /// <summary>
    /// vmtex mesh graft-compare (T11-8e, optional): builds a graft-compare job from the plugin's graft
    /// dump and the genitals template, runs it and prints the report. Exit code 3 when they differ.
    /// </summary>
    private static int GraftCompare(Options options)
    {
        var template = options.FullPath("--template") ?? throw new JobException("Give the genitals UV template with --template (G2F GENS (defaultmat).png).");
        if (!File.Exists(template))
            throw new JobException($"No template at {template}.");
        var output = options.FullPath("--out") ?? Path.GetFullPath(Path.Combine("out", "review", "T11-8e"));
        var job = BuildJob(GraftCompareJob.TypeName, [options.Positional[1], template], options, output);
        if (options.Value("--save") is { } save)
        {
            if (File.Exists(save))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(save);
            Console.WriteLine($"wrote {save}");
        }
        var result = JobRunner.Run(job, Environment.CurrentDirectory);
        Report(result);
        var report = result.Files.First(f => f.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        var text = File.ReadAllText(report.Path);
        Console.Write(text);
        return text.Contains(GraftMeshComparison.DifferentLine, StringComparison.Ordinal) ? ExitFlagged : 0;
    }

    /// <summary>Runs a sheet job directly. Without --out the sheet goes to out/review/sheet under the current folder.</summary>
    private static int Sheet(Options options)
    {
        var kind = options.Positional[0].ToLowerInvariant();
        if (!SheetJob.Kinds.Contains(kind))
            throw new JobException($"vmtex sheet: kind is {string.Join(", ", SheetJob.Kinds)}, not \"{options.Positional[0]}\".");
        var output = options.FullPath("--out") ?? Path.GetFullPath(Path.Combine("out", "review", "sheet"));
        var job = BuildJob(SheetJob.TypeName, options.Positional.Skip(1), options, output);
        job.Parameters["kind"] = kind;
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
    }

    /// <summary>A job with absolute paths, so the file means the same wherever it's run from.</summary>
    private static JobFile BuildJob(string type, IEnumerable<string> inputs, Options options, string? defaultOutput = null)
    {
        var job = new JobFile
        {
            Type = JobRegistry.CreateDefault().Get(type).Type,
            Inputs = inputs.Select(AbsoluteInput).ToList(),
            Output = options.FullPath("--out") ?? defaultOutput ?? throw new JobException("Give an output folder with --out."),
            Packages = options.FullPath("--packages"),
        };
        if (options.Value("--seed") is { } seed)
        {
            job.Seed = int.TryParse(seed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)
                ? s
                : throw new JobException($"--seed {seed} isn't a whole number.");
        }
        foreach (var param in options.Values("--param"))
        {
            var equals = param.IndexOf('=');
            if (equals <= 0)
                throw new JobException($"--param {param}: write it as name=value.");
            job.Parameters[param[..equals]] = ParamValue(param[(equals + 1)..]);
        }
        return job;
    }

    /// <summary>Plain files and .var paths made absolute; references stay references.</summary>
    private static string AbsoluteInput(string input)
    {
        if (!PackageEntryReader.TryParse(input, out var package))
            return Path.GetFullPath(input);
        return package!.VarPath is { } varPath ? (package with { VarPath = Path.GetFullPath(varPath) }).ToString() : package.ToString();
    }

    /// <summary>Numbers and booleans become JSON numbers and booleans; anything else a string.</summary>
    private static JsonNode? ParamValue(string text)
    {
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
            return l;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return double.IsFinite(d) ? d : throw new JobException($"\"{text}\" isn't a finite number.");
        if (bool.TryParse(text, out var b))
            return b;
        return text;
    }

    private static int Report(JobResult result)
    {
        foreach (var file in result.Files)
            Console.WriteLine($"{(file.Written ? "wrote" : "same ")} {file.Path}");
        return 0;
    }

    private static int Fail(string message, int code = ExitError)
    {
        Console.Error.WriteLine(message);
        return code;
    }

    /// <summary>Positional arguments plus --name value options (some repeatable) and bare flags.</summary>
    private sealed class Options
    {
        private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "--16", "--no-seams", "--confirm", "--no-pad", "--no-nail-fix", "--stage", "--force", "--detect-only", "--no-sheet", "--no-sclera", "--no-makeup-detail", "--no-lip-detail", "--no-share" };
        private readonly List<(string Name, string? Value)> _named = [];

        public List<string> Positional { get; } = [];

        public static Options Parse(IEnumerable<string> args)
        {
            var options = new Options();
            using var e = args.GetEnumerator();
            while (e.MoveNext())
            {
                var arg = e.Current;
                if (!arg.StartsWith("--", StringComparison.Ordinal))
                    options.Positional.Add(arg);
                else if (Flags.Contains(arg))
                    options._named.Add((arg, null));
                else if (e.MoveNext())
                    options._named.Add((arg, e.Current));
                else
                    throw new JobException($"{arg} needs a value.");
            }
            return options;
        }

        public bool Has(string name) => _named.Any(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        public IEnumerable<string> Values(string name) =>
            _named.Where(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && n.Value is not null).Select(n => n.Value!);

        public string? Value(string name) => Values(name).LastOrDefault();

        public string? FullPath(string name) => Value(name) is { } v ? Path.GetFullPath(v) : null;
    }
}
