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
    internal JobContext(JobFile job, IReadOnlyList<JobInput> inputs, JobOutputWriter output, string baseFolder,
        IProgress<JobProgress>? progress = null, CancellationToken cancellation = default)
    {
        BaseFolder = baseFolder;
        Job = job;
        Inputs = inputs;
        Parameters = new JobParameters(job.Parameters);
        Output = output;
        _progress = progress;
        Cancellation = cancellation;
    }

    private readonly IProgress<JobProgress>? _progress;

    /// <summary>
    /// Set when the user cancels the run (T9-4). Handlers check it between steps through
    /// <see cref="Report"/>; the output writer checks it before every file. A cancelled run leaves no
    /// outputs: <see cref="JobRunner.Run(JobFile, string, JobRegistry?, IProgress{JobProgress}?, CancellationToken)"/>
    /// removes what it wrote.
    /// </summary>
    public CancellationToken Cancellation { get; }

    /// <summary>
    /// Says which step the job is on (for the Texture Studio's progress line) and stops the run with
    /// <see cref="OperationCanceledException"/> when it was cancelled. Never changes a result: same
    /// job and seed, same bytes, with or without progress.
    /// </summary>
    /// <param name="step">What is being done now: "Converting torso".</param>
    /// <param name="fraction">How far the whole job is, 0 to 1, when the handler knows; null otherwise.</param>
    public void Report(string step, double? fraction = null)
    {
        Cancellation.ThrowIfCancellationRequested();
        _progress?.Report(new JobProgress(step, fraction));
    }

    /// <summary>
    /// A context for one step of a combined job (T9-5 <c>body-swap</c>): another job type's handler
    /// run on <paramref name="job"/>'s parameters and <paramref name="inputs"/>, writing through this
    /// run's output writer (so a run that stops removes the step's files too), with the same seed,
    /// cancellation and progress, its steps named "<paramref name="step"/>: …".
    /// </summary>
    internal JobContext ForStep(JobFile job, IReadOnlyList<JobInput> inputs, string step) =>
        new(job, inputs, Output, BaseFolder, _progress is null ? null : new StepProgress(step, _progress), Cancellation);

    private sealed class StepProgress(string step, IProgress<JobProgress> inner) : IProgress<JobProgress>
    {
        public void Report(JobProgress value) => inner.Report(value with { Step = $"{step}: {value.Step}" });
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

    internal JsonNode? Find(string name) =>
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

/// <summary>Where a run is (T9-4): the step's text and, when known, how far the whole job is (0 to 1).</summary>
public sealed record JobProgress(string Step, double? Fraction = null);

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
    public static JobResult Run(JobFile job, string baseFolder, JobRegistry? registry = null) =>
        Run(job, baseFolder, registry, null, CancellationToken.None);

    /// <summary>
    /// Runs a job with progress and cancel (T9-4). A run that doesn't finish, cancelled
    /// (<see cref="OperationCanceledException"/>) or failed, leaves no partial outputs: every file this
    /// run wrote is deleted again, and so is every folder it created that is empty afterwards. Files
    /// that were already there with the same bytes (an earlier, finished run of the same job) stay.
    /// Progress and cancel never change what a finished run writes.
    /// </summary>
    public static JobResult Run(JobFile job, string baseFolder, JobRegistry? registry, IProgress<JobProgress>? progress, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var (handler, resolved, inputs) = Prepare(job, baseFolder, registry);
        progress?.Report(new JobProgress("Reading the inputs"));
        resolved.ResolvedInputs = inputs.Select(ResolvedInput.Of).ToList();
        cancellation.ThrowIfCancellationRequested();

        var writer = new JobOutputWriter(resolved.Output, progress, cancellation);
        try
        {
            progress?.Report(new JobProgress($"Running {handler.Type}"));
            handler.Run(new JobContext(resolved, inputs, writer, Path.GetFullPath(baseFolder), progress, cancellation));
            writer.Write("job", ".json", Encoding.UTF8.GetBytes(resolved.ToJson()));
        }
        catch
        {
            writer.RemoveWritten();
            throw;
        }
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
