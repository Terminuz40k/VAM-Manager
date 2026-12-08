using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Packages;
using VarManager.Textures.Color;
using VarManager.Textures.Jobs;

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
          vmtex uv-wire <figure.dsf> <uvset.dsf> [<genitalia.dsf> <genitalia-uvset.dsf>] --tile <name>
                        --out <folder> [--background <png>] [--resolution <n>] [--cache <folder>] [--no-seams]
                     UV wireframe and seam overlay of one tile (face, torso, limbs, genitals)
          vmtex sheet relit <normal> [<diffuse>] [--out <folder>] [--param <name>=<value>]...
          vmtex sheet compare <before> <after> [--param map=normal] [--out <folder>] ...
          vmtex sheet compare <before diffuse> <after diffuse> <before normal> <after normal> ...
          vmtex sheet uv <image> <uv.json> [--out <folder>] ...
                     write a review sheet PNG (default folder out/review/sheet); params: convention,
                     cell, elevation, maxDeltaE, maxAngle; regions only in a job file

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
                "uv-wire" when options.Positional.Count >= 2 => UvWire(options),
                "sheet" when options.Positional.Count >= 2 => Sheet(options),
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
        private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "--16", "--no-seams" };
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
