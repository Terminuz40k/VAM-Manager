using System.IO;
using VarManager.Textures.Genitals;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The files the Cleanup tab reads the genitals map's layout from (T7-8): the genitals UV template in the
/// DAZ files folder and VaM's own FemaleBase maps, all read in place.
/// </summary>
internal sealed record GenitalLayoutFiles(string Template, string FemaleBase, string Torso, string Genitals)
{
    /// <summary>The files with their dates and sizes: results worked out from others aren't used again.</summary>
    public string Key => string.Join("|", new[] { Template, Torso, Genitals }.Select(p => new FileInfo(p)).Select(f => $"{f.FullName}:{f.Length}:{f.LastWriteTimeUtc.Ticks}"));

    /// <summary>Finds them, adding a row for each to <paramref name="sources"/>; null and what to add in <paramref name="problem"/> when one is missing.</summary>
    public static GenitalLayoutFiles? Find(string? vam, string? dazFiles, List<StudioSourceRow> sources, out string? problem)
    {
        problem = null;
        var template = GenitalTemplate.Find([dazFiles]);
        if (template is not null)
        {
            sources.Add(new StudioSourceRow("Genitals UV template", Path.GetFileName(template), template));
        }
        else
        {
            sources.Add(new StudioSourceRow("Genitals UV template", $"{GenitalTemplate.FileName} not found", null, IsMissing: true));
            problem = $"To clean the genitals map, put the genitals UV template \"{GenitalTemplate.FileName}\" in the DAZ files folder ({dazFiles ?? "VarManagerData\\DAZ files"}), then press Check again.";
        }

        if (string.IsNullOrWhiteSpace(vam))
        {
            sources.Add(new StudioSourceRow("VaM's FemaleBase maps", "The VaM folder isn't set", null, IsMissing: true));
            problem = Join(problem, "Set the VaM folder in Settings: cleaning the genitals map reads VaM's own FemaleBase maps.");
            return null;
        }
        var folder = FemaleBaseMaps.Folder(vam);
        try
        {
            var (torso, genitals) = FemaleBaseMaps.Find(folder);
            sources.Add(new StudioSourceRow("VaM's FemaleBase maps", $"{Path.GetFileName(torso)}, {Path.GetFileName(genitals)}", folder));
            return template is null ? null : new GenitalLayoutFiles(template, folder, torso, genitals);
        }
        catch (FileNotFoundException e)
        {
            sources.Add(new StudioSourceRow("VaM's FemaleBase maps", "not found", null, IsMissing: true));
            problem = Join(problem, e.Message);
            return null;
        }
    }

    private static string Join(string? first, string second) => first is null ? second : $"{first} {second}";
}
