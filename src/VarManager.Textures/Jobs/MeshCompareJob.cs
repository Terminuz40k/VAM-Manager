using System.Text;
using VarManager.Textures.Daz;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "mesh-compare" (T2-5, optional): checks a VaM mesh dump from the plugin against a .dsf figure
/// and UV set, and writes the report as <c>mesh-compare_&lt;hash&gt;.txt</c>: the largest position
/// and UV differences and a RESULT line (MATCH or DIFFERENT).
/// </summary>
/// <remarks>
/// Inputs, in order: the dump (<c>meshdump-&lt;uvset&gt;.json</c> from
/// <c>&lt;VaM&gt;/Saves/PluginData/VarManager/</c>), the figure .dsf (Genesis2Female.dsf) and the UV
/// set .dsf, all plain files. Parameters: <c>maxPosition</c> (cm, default 0.01) and <c>maxUv</c>
/// (UV units, default 0.0001), the limits for MATCH. Nothing else uses this job; skipping it
/// changes nothing.
/// </remarks>
public sealed class MeshCompareJob : IJobHandler
{
    public const string TypeName = "mesh-compare";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["maxPosition", "maxUv"];

    public void Run(JobContext context)
    {
        if (context.Inputs.Count != 3)
            throw new JobException($"mesh-compare: give the mesh dump, the figure .dsf and the UV set .dsf ({context.Inputs.Count} inputs given).");
        foreach (var input in context.Inputs)
        {
            if (input.FilePath is null)
                throw new JobException($"mesh-compare: \"{input.Source}\" must be a plain file.");
        }
        var maxPosition = context.Parameters.GetDouble("maxPosition", MeshDumpComparison.DefaultMaxPositionCm);
        var maxUv = context.Parameters.GetDouble("maxUv", MeshDumpComparison.DefaultMaxUv);
        if (maxPosition < 0 || maxUv < 0)
            throw new JobException("mesh-compare: maxPosition and maxUv can't be negative.");

        string report;
        try
        {
            context.Report("Reading the mesh dump");
            var dump = MeshDumpFile.Load(context.Inputs[0].FilePath!);
            context.Report("Reading the .dsf files");
            var figure = DsfReader.LoadGeometry(context.Inputs[1].FilePath!);
            var uvSet = DsfReader.LoadUvSet(context.Inputs[2].FilePath!);
            context.Report("Comparing");
            report = MeshDumpComparison.Compare(dump, figure, uvSet).Describe(maxPosition, maxUv);
        }
        catch (Exception e) when (e is DsfFormatException or InvalidDataException)
        {
            throw new JobException("mesh-compare: " + e.Message, e);
        }
        context.Output.Write("mesh-compare", ".txt", Encoding.UTF8.GetBytes(report));
    }
}
