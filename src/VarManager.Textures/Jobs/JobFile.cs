using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Data;

namespace VarManager.Textures.Jobs;

/// <summary>
/// job.json: everything one Phase 2 operation needs, so the same file always gives the same output
/// (docs/phase2/SPEC.md section 2, texture rule 5). The UI and vmtex only build and run these files.
/// </summary>
/// <remarks>
/// Written camelCase and read leniently (comments, trailing commas, numbers as strings, any casing)
/// with the same options as Var Manager's other data files. Fields are only ever added; a file with a
/// newer <see cref="SchemaVersion"/> than this build knows is refused rather than half-understood.
/// </remarks>
public sealed class JobFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>The Var Manager version that wrote the file. Informational: runs don't depend on it.</summary>
    public string ToolVersion { get; set; } = AppVersion.Current;

    /// <summary>What to run: "resave", later "convert", "clean", "brows"… Matched case-insensitively.</summary>
    public string Type { get; set; } = "";

    /// <summary>
    /// Input maps, in order. Each is a plain file path, a .var path with an entry
    /// (<c>C:\…\Creator.Package.12.var:/Custom/…</c>) or a VaM reference (<c>Creator.Package.12:/Custom/…</c>),
    /// which is looked up in <see cref="Packages"/>. Relative paths are relative to the job file's folder.
    /// </summary>
    public List<string> Inputs { get; set; } = [];

    /// <summary>Parameters of the job type, free-form; each handler documents its own.</summary>
    public JsonObject Parameters { get; set; } = [];

    /// <summary>The seed for anything random. Handlers take randomness only from here.</summary>
    public int Seed { get; set; }

    /// <summary>The folder outputs go to. Never an input's folder, never inside a .var.</summary>
    public string Output { get; set; } = "";

    /// <summary>Where to find packages named by reference (searched recursively), or null.</summary>
    public string? Packages { get; set; }

    /// <summary>
    /// Written by the runner into the job copy next to the outputs: what each input resolved to on
    /// that run (the concrete .var for a reference such as <c>.latest</c>) and the SHA-256 of its
    /// bytes. Ignored when a job is run; <see cref="Inputs"/> stays as written, so a copy can be run
    /// again against an updated package.
    /// </summary>
    public List<ResolvedInput>? ResolvedInputs { get; set; }

    public static JobFile Load(string path) => Parse(File.ReadAllText(path, Encoding.UTF8));

    public static JobFile Parse(string json)
    {
        var job = JsonSerializer.Deserialize<JobFile>(json.TrimStart('\uFEFF'), JsonDefaults.DataFile)
            ?? throw new JobException("The job file is empty.");
        job.Inputs ??= [];
        job.Parameters ??= [];
        if (job.SchemaVersion > CurrentSchemaVersion)
            throw new JobException($"The job file has schema version {job.SchemaVersion}; this vmtex reads up to {CurrentSchemaVersion}. Use a newer build.");
        return job;
    }

    /// <summary>The job as indented JSON. Same job, same text, so the copy next to the outputs is reproducible.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonDefaults.DataFile);

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, ToJson(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>A deep copy, so resolving paths never changes the caller's job.</summary>
    public JobFile Clone() => Parse(ToJson());
}

/// <summary>A job that can't run as written: bad file, unknown type, missing input, bad parameter.</summary>
public class JobException : Exception
{
    public JobException(string message)
        : base(message)
    {
    }

    public JobException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// A job that would break a texture safety rule (writing into an input's folder, into a .var, over a
/// different file). vmtex exits with its own code for these.
/// </summary>
public sealed class JobRefusedException : JobException
{
    public JobRefusedException(string message)
        : base(message)
    {
    }
}

/// <summary>One input as a run resolved it. See <see cref="JobFile.ResolvedInputs"/>.</summary>
public sealed class ResolvedInput
{
    /// <summary>The input as the job names it.</summary>
    public string Input { get; set; } = "";

    /// <summary>The .var file the input was read from, or null for a plain file.</summary>
    public string? Package { get; set; }

    /// <summary>SHA-256 of the input's bytes, lower-case hex.</summary>
    public string Sha256 { get; set; } = "";

    internal static ResolvedInput Of(JobInput input)
    {
        using var stream = input.OpenRead();
        return new ResolvedInput
        {
            Input = input.Source,
            Package = input.VarPath,
            Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)),
        };
    }
}
