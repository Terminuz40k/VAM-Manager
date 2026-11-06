using System;
using System.Collections.Generic;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>Something to pick for a look: an appearance preset to apply or a scene to open, as a VaM path.</summary>
    public sealed class LookChoice
    {
        /// <summary>What the picker shows: the file name without folder, extension or "Preset_".</summary>
        public string Label;

        /// <summary>"Creator.Package.1:/Custom/..." inside the package, or a loose path for a generated preset.</summary>
        public string Path;

        public bool Generated;
    }

    /// <summary>
    /// The appearance presets a look can apply (P3-1), shipped or generated, and the scenes it can open
    /// (P3-2). Shipped presets come first, then generated ones, each by name.
    /// </summary>
    /// <remarks>
    /// Plugin-compatible: pure string logic, C# 7.3. Only .vap presets count: VaM's appearance preset
    /// manager loads those, while legacy Saves/Person/appearance looks load through the old menu.
    /// </remarks>
    public static class LookPresets
    {
        private const string PresetFolder = "Custom/Atom/Person/Appearance/";

        /// <param name="entries">Files in the package, as entries ("Custom/Atom/Person/Appearance/A/B.vap").</param>
        /// <param name="generated">Loose files in the look's generated preset folder (P4).</param>
        public static List<LookChoice> Presets(PluginLook look, IEnumerable<string> entries, IEnumerable<string> generated)
        {
            var shipped = (entries ?? Enumerable.Empty<string>())
                .Select(e => (e ?? "").Replace('\\', '/').TrimStart('/'))
                .Where(e => e.StartsWith(PresetFolder, StringComparison.OrdinalIgnoreCase) && e.EndsWith(".vap", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(e => new LookChoice { Label = Name(e), Path = look.FullName + ":/" + e })
                .OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase);
            var made = (generated ?? Enumerable.Empty<string>())
                .Select(e => (e ?? "").Replace('\\', '/'))
                .Where(e => e.EndsWith(".vap", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(e => new LookChoice { Label = Name(e) + " (generated)", Path = e, Generated = true })
                .OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase);
            return shipped.Concat(made).ToList();
        }

        /// <summary>The look's scenes, in index order, to open in VaM.</summary>
        public static List<LookChoice> Scenes(PluginLook look)
        {
            return look.Scenes.Where(s => !string.IsNullOrEmpty(s.Path))
                .Select(s => new LookChoice { Label = Name(s.Path), Path = look.FullName + ":/" + s.Path.Replace('\\', '/').TrimStart('/') })
                .ToList();
        }

        /// <summary>Labels made unique, so a picker can map a label back to its choice.</summary>
        public static List<string> Labels(List<LookChoice> choices)
        {
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var labels = new List<string>();
            foreach (var choice in choices)
            {
                int count;
                seen.TryGetValue(choice.Label, out count);
                seen[choice.Label] = count + 1;
                labels.Add(count == 0 ? choice.Label : choice.Label + " (" + (count + 1) + ")");
            }
            return labels;
        }

        private static string Name(string path)
        {
            var name = path.Substring(path.LastIndexOf('/') + 1);
            var dot = name.LastIndexOf('.');
            if (dot > 0)
                name = name.Substring(0, dot);
            return name.StartsWith("Preset_", StringComparison.OrdinalIgnoreCase) && name.Length > 7 ? name.Substring(7) : name;
        }
    }
}
