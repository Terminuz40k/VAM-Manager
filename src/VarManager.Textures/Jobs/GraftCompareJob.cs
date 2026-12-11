using System.Text;
using VarManager.Textures.Daz;
using VarManager.Textures.Genitals;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "graft-compare" (T11-8e, optional; docs/phase2/T11-8-genitals-tile.md 3.5): compares the genitals
/// graft mesh from the plugin's graft dump with the genitals UV template's graft islands, and writes
/// the report (<c>graft-compare_&lt;hash&gt;.txt</c>, ending in RESULT: MATCH or DIFFERENT) and, by
/// default, the review sheet (<c>graft-compare-sheet_&lt;hash&gt;.png</c>).
/// </summary>
/// <remarks>
/// Inputs, in order: the graft dump (<c>meshdump-graft-&lt;uvset&gt;.json</c> from
/// <c>&lt;VaM&gt;/Saves/PluginData/VarManager/</c>) and the template (<c>G2F GENS (defaultmat).png</c>),
/// both plain files. Parameters: <c>material</c> (default defaultmat), <c>tolerance</c> (px at 4096,
/// default 4), <c>maxDifference</c> (default 0.01), <c>sheet</c> (default true). Nothing else uses
/// this job; skipping it changes nothing.
/// </remarks>
public sealed class GraftCompareJob : IJobHandler
{
    public const string TypeName = "graft-compare";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["material", "tolerance", "maxDifference", "sheet"];

    public void Run(JobContext context)
    {
        if (context.Inputs.Count != 2)
            throw new JobException($"{TypeName}: give the graft dump and the genitals UV template ({context.Inputs.Count} inputs given).");
        if (context.Inputs[0].FilePath is null)
            throw new JobException($"{TypeName}: \"{context.Inputs[0].Source}\" must be a plain file.");
        var p = context.Parameters;
        var d = GraftCompareOptions.Default;
        var options = new GraftCompareOptions
        {
            Material = p.GetString("material", d.Material) ?? d.Material,
            Tolerance = p.GetDouble("tolerance", d.Tolerance),
            MaxDifference = p.GetDouble("maxDifference", d.MaxDifference),
        };
        try
        {
            options.Validate();
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        GraftMeshComparison result;
        Imaging.PlanarImage template;
        try
        {
            context.Report("Reading the graft dump", 0.05);
            var dump = MeshDumpFile.Load(context.Inputs[0].FilePath!);
            context.Report("Reading the template", 0.15);
            template = context.Inputs[1].LoadImage().Image;
            context.Report("Comparing", 0.3);
            result = GraftMeshComparison.Compare(dump, template, options);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        context.Output.Write(TypeName, ".txt", Encoding.UTF8.GetBytes(result.Describe()));
        if (p.GetBool("sheet", true))
        {
            context.Report("Rendering the review sheet", 0.8);
            context.Output.WritePng("graft-compare-sheet", result.RenderSheet(template));
        }
    }
}
