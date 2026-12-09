using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VarManager.Textures.Jobs;

/// <summary>One job type: "resave", later "convert", "clean"… Must be a pure function of its context.</summary>
public interface IJobHandler
{
    /// <summary>The job.json "type" this handler runs.</summary>
    string Type { get; }

    /// <summary>
    /// The parameter names this job type reads. A job naming any other parameter is refused before
    /// it runs, so a misspelt name can't silently fall back to a default. Null means not checked;
    /// new handlers should declare their names.
    /// </summary>
    IReadOnlyCollection<string>? ParameterNames => null;

    /// <summary>
    /// Reads the inputs, computes, and writes every result through <see cref="JobContext.Output"/>.
    /// Randomness only from <see cref="JobContext.Seed"/>; no clock, no thread-timing dependent results.
    /// </summary>
    void Run(JobContext context);
}

/// <summary>What a handler gets: resolved inputs, parameters, seed and the output writer.</summary>
public sealed class JobContext
{
    internal JobContext(JobFile job, IReadOnlyList<JobInput> inputs, JobOutputWriter output, string baseFolder)
    {
        BaseFolder = baseFolder;
        Job = job;
        Inputs = inputs;
        Parameters = new JobParameters(job.Parameters);
        Output = output;
    }

    /// <summary>The folder relative paths in the job are resolved against (the job file's folder).</summary>
    public string BaseFolder { get; }

    /// <summary>The job as run, with paths made absolute.</summary>
    public JobFile Job { get; }

    public IReadOnlyList<JobInput> Inputs { get; }

    public JobParameters Parameters { get; }

    public int Seed => Job.Seed;

    public JobOutputWriter Output { get; }

    /// <summary>
    /// A random source for this job. <see cref="Random(int)"/> with a seed uses .NET's fixed legacy
    /// algorithm, so the sequence is the same on every run. Use it from one thread only.
    /// </summary>
    public Random CreateRandom() => new(Seed);
}

/// <summary>
/// Typed, lenient access to a job's parameters: names match case-insensitively and numbers or booleans
/// may be written as strings, like the rest of Var Manager's JSON.
/// </summary>
public sealed class JobParameters
{
    private readonly JsonObject _values;

    public JobParameters(JsonObject values) => _values = values;

    public bool Has(string name) => Find(name) is not null;

    public int GetInt(string name, int fallback)
    {
        var node = Find(name);
        if (node is null)
            return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var i))
                return i;
            if (value.TryGetValue<double>(out var d) && d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue)
                return (int)d;
            if (value.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out i))
                return i;
        }
        throw new JobException($"Parameter \"{name}\" should be a whole number, not {node.ToJsonString()}.");
    }

    public double GetDouble(string name, double fallback)
    {
        var node = Find(name);
        if (node is null)
            return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<double>(out var d))
                return d;
            if (value.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return d;
        }
        throw new JobException($"Parameter \"{name}\" should be a number, not {node.ToJsonString()}.");
    }

    public bool GetBool(string name, bool fallback)
    {
        var node = Find(name);
        if (node is null)
            return fallback;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var b))
                return b;
            if (value.TryGetValue<string>(out var s) && bool.TryParse(s, out b))
                return b;
        }
        throw new JobException($"Parameter \"{name}\" should be true or false, not {node.ToJsonString()}.");
    }

    public string? GetString(string name, string? fallback)
    {
        var node = Find(name);
        if (node is null)
            return fallback;
        return node is JsonValue value && value.TryGetValue<string>(out var s) ? s : node.ToJsonString();
    }

    private JsonNode? Find(string name) =>
        _values.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
}

/// <summary>
/// The job types vmtex knows. <see cref="CreateDefault"/> finds every public, non-abstract
/// <see cref="IJobHandler"/> with a parameterless constructor in this assembly, so a new job type
/// is a new class and never an edit here (items built side by side don't touch the same lines).
/// </summary>
public sealed class JobRegistry
{
    private readonly Dictionary<string, IJobHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);

    public static JobRegistry CreateDefault()
    {
        var registry = new JobRegistry();
        foreach (var type in DiscoverHandlerTypes())
            registry.Register((IJobHandler)Activator.CreateInstance(type)!);
        return registry;
    }

    /// <summary>
    /// The handler classes <see cref="CreateDefault"/> registers: top-level, public, concrete, in a
    /// fixed (ordinal name) order. A public handler without a parameterless constructor throws
    /// rather than being skipped silently.
    /// </summary>
    /// <remarks>
    /// Reflection is invisible to the trimmer: if publishing ever turns on PublishTrimmed or
    /// NativeAOT, root these types (DynamicallyAccessedMembers or a descriptor) or handlers vanish.
    /// </remarks>
    internal static IEnumerable<Type> DiscoverHandlerTypes()
    {
        var types = typeof(JobRegistry).Assembly.GetTypes()
            .Where(t => t is { IsPublic: true, IsAbstract: false, IsInterface: false } && typeof(IJobHandler).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
        foreach (var type in types)
        {
            if (type.GetConstructor(Type.EmptyTypes) is null)
                throw new InvalidOperationException($"Job handler {type.FullName} needs a public parameterless constructor to be registered.");
        }
        return types;
    }

    public IEnumerable<string> Types => _handlers.Keys.Order(StringComparer.Ordinal);

    public JobRegistry Register(IJobHandler handler)
    {
        if (!_handlers.TryAdd(handler.Type, handler))
            throw new InvalidOperationException($"Job type \"{handler.Type}\" is registered twice.");
        return this;
    }

    public IJobHandler Get(string type) =>
        _handlers.TryGetValue(type ?? "", out var handler)
            ? handler
            : throw new JobException($"Unknown job type \"{type}\". Known types: {string.Join(", ", Types)}.");
}

/// <summary>What a run produced: the outputs in order, the job copy last.</summary>
public sealed record JobResult(JobFile Job, string OutputFolder, IReadOnlyList<JobOutputFile> Files);

/// <summary>
/// Runs job files: resolves inputs, enforces the output rules, calls the job type's handler and keeps
/// a copy of the job next to the outputs (each generated look keeps its job.json).
/// </summary>
public static class JobRunner
{
    /// <summary>Loads and runs a job file; relative paths in it are relative to its folder.</summary>
    public static JobResult RunFile(string jobPath, string? packagesOverride = null, JobRegistry? registry = null)
    {
        JobFile job;
        try
        {
            job = JobFile.Load(jobPath);
        }
        catch (JsonException ex)
        {
            throw new JobException($"\"{jobPath}\" isn't a valid job file: {ex.Message}", ex);
        }
        if (!string.IsNullOrEmpty(packagesOverride))
            job.Packages = Path.GetFullPath(packagesOverride);
        return Run(job, Path.GetDirectoryName(Path.GetFullPath(jobPath))!, registry);
    }

    /// <summary>Runs a job. <paramref name="baseFolder"/> anchors relative paths in it.</summary>
    public static JobResult Run(JobFile job, string baseFolder, JobRegistry? registry = null)
    {
        var (handler, resolved, inputs) = Prepare(job, baseFolder, registry);
        resolved.ResolvedInputs = inputs.Select(ResolvedInput.Of).ToList();

        var writer = new JobOutputWriter(resolved.Output);
        handler.Run(new JobContext(resolved, inputs, writer, Path.GetFullPath(baseFolder)));
        writer.Write("job", ".json", Encoding.UTF8.GetBytes(resolved.ToJson()));
        return new JobResult(resolved, writer.Folder, writer.Files);
    }

    /// <summary>
    /// The checks <see cref="Run"/> makes before the handler starts, without reading an image or
    /// writing anything (T9-1: the Texture Studio checks the jobs it builds): a known type, an output
    /// folder, only the handler's own parameter names, every input there, and an output folder that
    /// keeps out of the inputs' folders. Throws <see cref="JobException"/> like <see cref="Run"/>.
    /// Checks inside a handler (input counts, parameter ranges) still run only when the job runs.
    /// </summary>
    /// <returns>The handler that would run the job.</returns>
    public static IJobHandler Check(JobFile job, string baseFolder, JobRegistry? registry = null) =>
        Prepare(job, baseFolder, registry).Handler;

    private static (IJobHandler Handler, JobFile Resolved, List<JobInput> Inputs) Prepare(JobFile job, string baseFolder, JobRegistry? registry)
    {
        registry ??= JobRegistry.CreateDefault();
        var handler = registry.Get(job.Type);
        if (string.IsNullOrWhiteSpace(job.Output))
            throw new JobException("The job has no output folder.");
        if (handler.ParameterNames is { } known)
        {
            var unknown = job.Parameters.Select(p => p.Key)
                .Where(k => !known.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
            if (unknown.Count > 0)
                throw new JobException($"Unknown parameter(s) for \"{handler.Type}\": {string.Join(", ", unknown)}. Known: {(known.Count == 0 ? "none" : string.Join(", ", known))}.");
        }

        var resolved = job.Clone();
        resolved.Type = handler.Type;
        resolved.Output = Path.GetFullPath(job.Output, baseFolder);
        resolved.Packages = string.IsNullOrEmpty(job.Packages) ? null : Path.GetFullPath(job.Packages, baseFolder);
        var inputs = job.Inputs.Select(i => JobInput.Resolve(i, baseFolder, resolved.Packages)).ToList();
        resolved.Inputs = inputs.Select(i => i.Package is { } p ? p.ToString() : i.FilePath!).ToList();

        OutputRules.CheckFolder(resolved.Output, inputs.SelectMany(i => i.ProtectedFolders));
        return (handler, resolved, inputs);
    }
}
