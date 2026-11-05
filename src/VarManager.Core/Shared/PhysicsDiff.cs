using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>Breast or glute physics. Int constants, not an enum: VaM's plugin compiler crashes on enums.</summary>
    public static class PhysicsArea
    {
        public const int Breast = 0;

        public const int Glute = 1;
    }

    /// <summary>One physics parameter a look sets away from its default: parameter · default · the look's value.</summary>
    public sealed class PhysicsChange
    {
        /// <summary>One of the <see cref="PhysicsArea"/> constants.</summary>
        public int Area;
        public string Storable;
        public string Parameter;

        /// <summary>The default, or null when the defaults don't know this parameter.</summary>
        public string Default;

        public string Value;
    }

    /// <summary>
    /// Compares a look's breast and glute physics with the defaults (P5-1, docs/SPEC.md "Breast and glute
    /// physics"). Scenes leave out parameters at their default and presets write every value, so each
    /// value present is compared with its default; a value equal to its default is no change. Numbers
    /// compare by value, as VaM writes them as strings ("0.50" equals "0.5").
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic, C# 7.3. The defaults come from a live Person atom in VaM (P5-2).</remarks>
    public static class PhysicsDiff
    {
        public static readonly string[] BreastStorables = { "BreastControl", "BreastPhysicsMesh" };
        public static readonly string[] GluteStorables = { "GluteControl", "LowerPhysicsMesh" };

        /// <summary>Changes in a Person atom of a scene; empty when the atom isn't there or has no physics storables.</summary>
        /// <param name="defaults">Storable id → parameter → default value, as a fresh Person atom has them.</param>
        public static List<PhysicsChange> ForAtom(string sceneJson, string atomId, IDictionary<string, IDictionary<string, object>> defaults)
        {
            var scene = JsonLite.Parse(sceneJson) as Dictionary<string, object>;
            object atoms;
            if (scene == null || !scene.TryGetValue("atoms", out atoms) || !(atoms is List<object>))
                return new List<PhysicsChange>();
            var atom = ((List<object>)atoms).OfType<Dictionary<string, object>>()
                .FirstOrDefault(a => string.Equals(Text(a, "type"), "Person", StringComparison.Ordinal) && string.Equals(Text(a, "id"), atomId, StringComparison.Ordinal));
            return atom == null ? new List<PhysicsChange>() : ForStorables(Storables(atom), defaults);
        }

        /// <summary>Changes in a preset (appearance or physics).</summary>
        public static List<PhysicsChange> ForPreset(string presetJson, IDictionary<string, IDictionary<string, object>> defaults)
        {
            var preset = JsonLite.Parse(presetJson) as Dictionary<string, object>;
            return preset == null ? new List<PhysicsChange>() : ForStorables(Storables(preset), defaults);
        }

        /// <summary>Changes in the physics storables among <paramref name="storables"/>, breast first, in the order they are written.</summary>
        public static List<PhysicsChange> ForStorables(IEnumerable<Dictionary<string, object>> storables, IDictionary<string, IDictionary<string, object>> defaults)
        {
            var changes = new List<PhysicsChange>();
            foreach (var storable in storables)
            {
                var id = Text(storable, "id") ?? "";
                int area;
                if (BreastStorables.Contains(id, StringComparer.OrdinalIgnoreCase))
                    area = PhysicsArea.Breast;
                else if (GluteStorables.Contains(id, StringComparer.OrdinalIgnoreCase))
                    area = PhysicsArea.Glute;
                else
                    continue;

                var known = Lookup(defaults, id);
                foreach (var pair in storable)
                {
                    if (string.Equals(pair.Key, "id", StringComparison.Ordinal))
                        continue;
                    object fallback = null;
                    var hasDefault = known != null && known.TryGetValue(pair.Key, out fallback);
                    if (hasDefault && Same(pair.Value, fallback))
                        continue;
                    changes.Add(new PhysicsChange
                    {
                        Area = area,
                        Storable = id,
                        Parameter = pair.Key,
                        Default = hasDefault ? Show(fallback) : null,
                        Value = Show(pair.Value),
                    });
                }
            }
            return changes.OrderBy(c => c.Area).ToList();
        }

        /// <summary>"3 changed" or "default", for a badge.</summary>
        public static string Badge(IEnumerable<PhysicsChange> changes, int area)
        {
            var count = changes.Count(c => c.Area == area);
            return count == 0 ? "default" : count.ToString(CultureInfo.InvariantCulture) + " changed";
        }

        /// <summary>True when two values mean the same: numbers by value, true/false ignoring case, anything else as written.</summary>
        public static bool Same(object a, object b)
        {
            var x = Show(a);
            var y = Show(b);
            if (string.Equals(x, y, StringComparison.Ordinal))
                return true;
            double dx, dy;
            if (double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out dx)
                && double.TryParse(y, NumberStyles.Float, CultureInfo.InvariantCulture, out dy))
                return Math.Abs(dx - dy) <= 1e-5 * Math.Max(1.0, Math.Max(Math.Abs(dx), Math.Abs(dy)));
            bool bx, by;
            if (bool.TryParse(x, out bx) && bool.TryParse(y, out by))
                return bx == by;
            return false;
        }

        private static IDictionary<string, object> Lookup(IDictionary<string, IDictionary<string, object>> defaults, string id)
        {
            if (defaults == null)
                return null;
            foreach (var pair in defaults)
            {
                if (string.Equals(pair.Key, id, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            }
            return null;
        }

        private static IEnumerable<Dictionary<string, object>> Storables(Dictionary<string, object> owner)
        {
            object storables;
            return owner.TryGetValue("storables", out storables) && storables is List<object>
                ? ((List<object>)storables).OfType<Dictionary<string, object>>()
                : Enumerable.Empty<Dictionary<string, object>>();
        }

        /// <summary>A value as text: strings as they are, numbers invariant, objects and lists as compact JSON.</summary>
        private static string Show(object value)
        {
            if (value == null)
                return "null";
            if (value is string)
                return (string)value;
            if (value is bool)
                return (bool)value ? "true" : "false";
            if (value is double)
                return ((double)value).ToString("R", CultureInfo.InvariantCulture);
            return JsonLite.Write(value).Replace("\n", "").Replace("   ", "");
        }

        private static string Text(Dictionary<string, object> o, string name)
        {
            object value;
            return o.TryGetValue(name, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }
    }
}
