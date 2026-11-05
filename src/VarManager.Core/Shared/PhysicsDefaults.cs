using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// The breast and glute physics defaults the plugin reads from a live Person atom (P5-2), kept in
    /// Saves/PluginData/VarManager/physics-defaults.json so diffs work in a scene without a Person, and
    /// the diff view built on <see cref="PhysicsDiff"/>.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over JSON text, C# 7.3. The plugin reads the atom and the files.</remarks>
    public static class PhysicsDefaults
    {
        public const int SchemaVersion = 1;
        public const string Path = PluginQueue.Folder + "/physics-defaults.json";

        /// <summary>Every storable whose defaults the plugin reads: breast first, then glute.</summary>
        public static IEnumerable<string> Storables
        {
            get { return PhysicsDiff.BreastStorables.Concat(PhysicsDiff.GluteStorables); }
        }

        /// <summary>physics-defaults.json for <paramref name="defaults"/>, with when and from which atom they were read.</summary>
        public static string ToJson(IDictionary<string, IDictionary<string, object>> defaults, string readFrom, DateTimeOffset at)
        {
            var storables = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in defaults)
                storables[pair.Key] = new Dictionary<string, object>(pair.Value, StringComparer.OrdinalIgnoreCase);
            var root = new Dictionary<string, object>
            {
                { "schemaVersion", (double)SchemaVersion },
                { "readFrom", readFrom ?? "" },
                { "readAt", at.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture) },
                { "storables", storables },
            };
            return JsonLite.Write(root);
        }

        /// <summary>The defaults in physics-defaults.json; null when the file is missing, unreadable, newer or empty.</summary>
        public static IDictionary<string, IDictionary<string, object>> FromJson(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;
            Dictionary<string, object> root;
            try
            {
                root = JsonLite.Parse(json) as Dictionary<string, object>;
            }
            catch (FormatException)
            {
                return null;
            }
            object version, storables;
            if (root == null || !root.TryGetValue("schemaVersion", out version) || Number(version) > SchemaVersion
                || !root.TryGetValue("storables", out storables) || !(storables is Dictionary<string, object>))
                return null;
            var result = new Dictionary<string, IDictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in (Dictionary<string, object>)storables)
            {
                var values = pair.Value as Dictionary<string, object>;
                if (values != null && values.Count > 0)
                    result[pair.Key] = values;
            }
            return result.Count == 0 ? null : result;
        }

        /// <summary>
        /// The diff view for one Person atom: a line per area with its badge, then one line per changed
        /// parameter ("BreastControl mass: 0.35 → 0.6").
        /// </summary>
        public static string Text(string atom, List<PhysicsChange> changes)
        {
            var text = new StringBuilder(atom).Append(": breast ").Append(PhysicsDiff.Badge(changes, PhysicsArea.Breast))
                .Append(", glute ").Append(PhysicsDiff.Badge(changes, PhysicsArea.Glute));
            foreach (var change in changes)
            {
                text.Append("\n  ").Append(change.Storable).Append(' ').Append(change.Parameter).Append(": ")
                    .Append(change.Default ?? "(no default)").Append(" \u2192 ").Append(change.Value);
            }
            return text.ToString();
        }

        /// <summary>"Physics: 5 changed" or "Physics: default" over every atom of a look, for the badge.</summary>
        public static string Badge(IEnumerable<List<PhysicsChange>> atoms)
        {
            var count = atoms.Sum(a => a.Count);
            return count == 0 ? "Physics: default" : "Physics: " + count.ToString(CultureInfo.InvariantCulture) + " changed";
        }

        private static double Number(object value)
        {
            if (value is double)
                return (double)value;
            double parsed;
            return double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }
    }
}
