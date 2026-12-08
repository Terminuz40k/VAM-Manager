namespace VarManager.Textures.Jobs;

/// <summary>
/// "resave": loads each input and saves it again as a lossless PNG, named after the input
/// (torsoD.jpg → torsoD_&lt;hash&gt;.png). The simplest real job; it proves the pipeline end to end.
/// </summary>
/// <remarks>Parameters: <c>bitDepth</c>, 8 (default) or 16.</remarks>
public sealed class ResaveJob : IJobHandler
{
    public const string TypeName = "resave";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["bitDepth"];

    public void Run(JobContext context)
    {
        var bitDepth = context.Parameters.GetInt("bitDepth", 8);
        if (bitDepth is not (8 or 16))
            throw new JobException($"resave: bitDepth is 8 or 16, not {bitDepth}.");
        if (context.Inputs.Count == 0)
            throw new JobException("resave: the job has no inputs.");
        foreach (var input in context.Inputs)
            context.Output.WritePng(input.Name, input.LoadImage().Image, bitDepth);
    }
}
