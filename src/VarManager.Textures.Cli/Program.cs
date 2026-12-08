using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Packages;
using VarManager.Textures.Color;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex: the command-line harness for the Phase 2 texture algorithms (docs/phase2/SPEC.md).
/// Every algorithm is a job type: vmtex builds job files and runs them (texture rule 5).
/// </summary>
public static class Program
{
    /// <summary>Exit code for a bad command, a bad job or a failed read.</summary>
    public const int ExitError = 1;

    /// <summary>Exit code when a job would break a texture safety rule (write into an input folder or a .var, overwrite).</summary>
    public const int ExitRefused = 2;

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
                     [--mask <name>]... [--res 4096] [--rules <file>] [--cache <folder>] --out <folder>
                     region masks from the 3D rules (all of the tile's masks without --mask)
          vmtex mask mirror <mask.png> --figure <.dsf> --uv <.dsf> --tile <tile> [--mode add|replace|only]
                     [--from left|right] [--cache <folder>] --out <folder>
                     mirror a mask to the other side of the body through the 3D surface
          vmtex mask combine <mask.png> <painted.png>... --op add|subtract|replace --out <folder>
                     apply hand-painted masks to a mask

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

    /// <summary>vmtex mask generate|mirror|combine: builds the mask job (logic in VarManager.Textures.Masks) and runs it.</summary>
    private static int Mask(Options options)
    {
        var sub = options.Positional[0].ToLowerInvariant();
        var rest = options.Positional.Skip(1);
        var (type, inputs) = sub switch
        {
            "generate" or "mirror" => (sub == "generate" ? GenerateMaskJob.TypeName : MirrorMaskJob.TypeName, MaskSources(options).Concat(rest)),
            "combine" => (CombineMaskJob.TypeName, rest),
            _ => throw new JobException($"vmtex mask {sub}: use generate, mirror or combine."),
        };
        var job = BuildJob(type, inputs, options);
        foreach (var (option, parameter) in new[] { ("--tile", "tile"), ("--mode", "mode"), ("--from", "from"), ("--op", "op") })
        {
            if (options.Value(option) is { } value)
                job.Parameters[parameter] = value;
        }
        foreach (var (option, parameter) in new[] { ("--rules", "rules"), ("--cache", "cache") })
        {
            if (options.FullPath(option) is { } value)
                job.Parameters[parameter] = value;
        }
        if (options.Values("--mask").Any())
            job.Parameters["masks"] = string.Join(",", options.Values("--mask"));
        if (options.Value("--res") is { } res)
            job.Parameters["resolution"] = ParamValue(res);
        if (type == GenerateMaskJob.TypeName && options.Value("--tile") is { } tile)
        {
            foreach (var note in MaskSourceFiles.Notes(tile))
                Console.WriteLine("note: " + note);
        }
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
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

    /// <summary>A job with absolute paths, so the file means the same wherever it's run from.</summary>
    private static JobFile BuildJob(string type, IEnumerable<string> inputs, Options options)
    {
        var job = new JobFile
        {
            Type = JobRegistry.CreateDefault().Get(type).Type,
            Inputs = inputs.Select(AbsoluteInput).ToList(),
            Output = options.FullPath("--out") ?? throw new JobException("Give an output folder with --out."),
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
            return d;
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
        private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "--16" };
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
