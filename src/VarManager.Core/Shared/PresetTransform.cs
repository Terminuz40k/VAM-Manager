using System;
using System.Collections.Generic;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>The presets made from one Person atom: appearance always, breast and glute physics when the atom has them.</summary>
    public sealed class PersonPresets
    {
        public string AtomId;

        /// <summary>The <c>.vap</c> text of the appearance preset.</summary>
        public string Appearance;

        /// <summary>The breast physics preset, or null when the atom has no breast physics storables.</summary>
        public string BreastPhysics;

        /// <summary>The glute physics preset, or null when the atom has no glute physics storables.</summary>
        public string GlutePhysics;

        /// <summary>Storables that are neither appearance nor a known kind to leave out; reported so they can be checked in VaM.</summary>
        public List<string> LeftOut = new List<string>();

        /// <summary>How many <c>SELF:/</c> references now name the package.</summary>
        public int ReferencesRewritten;
    }

    /// <summary>
    /// Makes presets from a Person atom in a scene (P4-1, docs/SPEC.md "Preset generation"). The scene
    /// JSON is transformed directly: the atom's appearance storables become an appearance preset, its
    /// breast and glute physics storables become physics presets, and <c>SELF:/</c> becomes
    /// <c>Creator.Package.Version:/</c> so the presets work outside the package.
    /// </summary>
    /// <remarks>
    /// What counts as appearance is an explicit list, taken from appearance presets VaM saves: the
    /// geometry (character, morphs, hair and clothing lists), skin and eye materials, textures, the
    /// anatomy and expression toggles, and every hair and clothing item storable. Item storables are
    /// named after the item: <c>Creator:Item</c>, <c>Creator:ItemSim</c>, or for built-in items
    /// <c>ItemMaterial</c>, <c>ItemSimWrapControl</c>; so a storable whose id starts with an item the
    /// geometry lists (or has a colon) belongs to that item. Controllers, bones, triggers,
    /// animation, plugins and the preset-manager storables are left out without a report; anything
    /// else is left out and reported. Plugin-compatible: pure logic, C# 7.3.
    /// </remarks>
    public static class PresetTransform
    {
        private static readonly HashSet<string> AppearanceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "geometry", "skin", "textures", "teeth", "tongue", "mouth", "irises", "sclera", "lacrimals",
            "FemaleEyelashes", "MaleEyelashes", "FemaleAnatomy", "FemaleAnatomyAlt", "MaleAnatomy",
            "BendFix", "BreastInOut", "EyelidControl", "JawControl", "AutoJawMouthMorph", "AutoExpressions",
            "rescaleObject", "SoftBodyPhysicsEnabler",
        };

        private static readonly HashSet<string> BreastIds = new HashSet<string>(PhysicsDiff.BreastStorables, StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> GluteIds = new HashSet<string>(PhysicsDiff.GluteStorables, StringComparer.OrdinalIgnoreCase);

        /// <summary>Behaviour storables a Person atom has that aren't appearance.</summary>
        private static readonly HashSet<string> BehaviourIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "HeadAudioSource", "Eyes", "PluginManager", "Preset" };

        /// <summary>Fields that only controllers, bones, triggers, animation, plugins and preset managers carry.</summary>
        private static readonly string[] NonAppearanceFields =
        {
            "position", "rotation", "localPosition", "localRotation", "rootPosition", "rootRotation",
            "trigger", "plugins", "presetName", "playbackEnabled", "steps", "lookMode",
        };

        public const string AppearanceRoot = "Custom/Atom/Person/Appearance";
        public const string BreastPhysicsRoot = "Custom/Atom/Person/BreastPhysics";
        public const string GlutePhysicsRoot = "Custom/Atom/Person/GlutePhysics";

        /// <summary>The ids of the Person atoms in a scene, in scene order.</summary>
        public static List<string> PersonAtoms(string sceneJson)
        {
            return Atoms(sceneJson).Select(a => Text(a, "id")).ToList();
        }

        /// <summary>
        /// The presets for one Person atom; null when the scene has no Person atom with that id.
        /// Throws <see cref="FormatException"/> when the scene isn't JSON.
        /// </summary>
        /// <param name="package">The package's full name, <c>Creator.Package.Version</c>, for <c>SELF:/</c> references.</param>
        /// <param name="physicsDefaults">
        /// Default physics values as a fresh Person atom has them (see <see cref="PhysicsDiff"/>). Breast or glute
        /// physics the look changes from these also go into the appearance preset, so it applies the look's
        /// physics too; physics at their defaults stay out of it. Null keeps all physics out.
        /// </param>
        public static PersonPresets Extract(string sceneJson, string atomId, string package, IDictionary<string, IDictionary<string, object>> physicsDefaults = null)
        {
            var atom = Atoms(sceneJson).FirstOrDefault(a => string.Equals(Text(a, "id"), atomId, StringComparison.Ordinal));
            if (atom == null)
                return null;

            var appearance = new List<object>();
            var breast = new List<object>();
            var glute = new List<object>();
            var result = new PersonPresets { AtomId = atomId };
            object storables;
            var all = ((atom.TryGetValue("storables", out storables) ? storables as List<object> : null) ?? new List<object>())
                .OfType<Dictionary<string, object>>()
                .ToList();
            var items = ItemNames(all);
            foreach (var storable in all)
            {
                var id = Text(storable, "id") ?? "";
                if (BreastIds.Contains(id) || GluteIds.Contains(id))
                {
                    (BreastIds.Contains(id) ? breast : glute).Add(storable);
                }
                else if (AppearanceIds.Contains(id) || id.IndexOf(':') >= 0 || items.Any(i => id.StartsWith(i, StringComparison.Ordinal)))
                {
                    appearance.Add(storable);
                }
                else if (!IsKnownNonAppearance(id, storable))
                {
                    result.LeftOut.Add(id);
                }
            }

            // Changed physics, area by area, join the appearance preset (user decision, P4-1).
            if (physicsDefaults != null)
            {
                foreach (var area in new[] { breast, glute })
                {
                    if (PhysicsDiff.ForStorables(area.Cast<Dictionary<string, object>>(), physicsDefaults).Count > 0)
                        appearance.AddRange(area);
                }
            }

            var self = package + ":/";
            int count;
            result.Appearance = Rewrite(Preset(appearance), self, out count);
            result.ReferencesRewritten = count;
            if (breast.Count > 0)
                result.BreastPhysics = Preset(breast);
            if (glute.Count > 0)
                result.GlutePhysics = Preset(glute);
            return result;
        }

        /// <summary>"Preset_Scene_Person 2.vap": VaM lists presets whose file name starts with "Preset_".</summary>
        public static string FileName(string scenePath, string atomId)
        {
            var scene = scenePath ?? "";
            var slash = scene.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0)
                scene = scene.Substring(slash + 1);
            var dot = scene.LastIndexOf('.');
            if (dot > 0)
                scene = scene.Substring(0, dot);
            return "Preset_" + Clean(scene) + "_" + Clean(atomId) + ".vap";
        }

        /// <summary>"Custom/Atom/Person/Appearance/Creator/Package": where a package's generated presets go.</summary>
        public static string Folder(string root, string creator, string package)
        {
            return root + "/" + Clean(creator) + "/" + Clean(package);
        }

        /// <summary>The hair and clothing items the geometry lists, by id and internal id, for naming their storables.</summary>
        private static List<string> ItemNames(List<Dictionary<string, object>> storables)
        {
            var names = new List<string>();
            var geometry = storables.FirstOrDefault(s => string.Equals(Text(s, "id"), "geometry", StringComparison.OrdinalIgnoreCase));
            if (geometry == null)
                return names;
            foreach (var list in new[] { "hair", "clothing" })
            {
                object items;
                if (!geometry.TryGetValue(list, out items) || !(items is List<object>))
                    continue;
                foreach (var item in ((List<object>)items).OfType<Dictionary<string, object>>())
                {
                    foreach (var key in new[] { "id", "internalId" })
                    {
                        var name = Text(item, key);
                        if (!string.IsNullOrEmpty(name))
                            names.Add(name);
                    }
                }
            }
            return names;
        }

        private static bool IsKnownNonAppearance(string id, Dictionary<string, object> storable)
        {
            if (BehaviourIds.Contains(id))
                return true;
            // Leftovers of items the person no longer wears: VaM keeps their sim and material storables.
            if (id.EndsWith("Material", StringComparison.OrdinalIgnoreCase) || id.EndsWith("Main", StringComparison.OrdinalIgnoreCase)
                || id.EndsWith("Sim", StringComparison.OrdinalIgnoreCase) || id.EndsWith("Style", StringComparison.OrdinalIgnoreCase))
                return true;
            if (id.StartsWith("plugin#", StringComparison.OrdinalIgnoreCase) || id.EndsWith("Presets", StringComparison.OrdinalIgnoreCase)
                || id.EndsWith("Control", StringComparison.OrdinalIgnoreCase) || id.EndsWith("Trigger", StringComparison.OrdinalIgnoreCase)
                || id.EndsWith("Animation", StringComparison.OrdinalIgnoreCase) || id.EndsWith("ToolOptions", StringComparison.OrdinalIgnoreCase))
                return true;
            return NonAppearanceFields.Any(storable.ContainsKey);
        }

        private static string Preset(List<object> storables)
        {
            var preset = new Dictionary<string, object>();
            preset["setUnlistedParamsToDefault"] = "true";
            preset["storables"] = storables;
            return JsonLite.Write(preset);
        }

        /// <summary>Replaces every <c>SELF:/</c> with the package reference.</summary>
        private static string Rewrite(string text, string self, out int count)
        {
            count = 0;
            var at = text.IndexOf("SELF:/", StringComparison.Ordinal);
            if (at < 0)
                return text;
            var result = new System.Text.StringBuilder();
            var from = 0;
            while (at >= 0)
            {
                result.Append(text, from, at - from).Append(self);
                count++;
                from = at + "SELF:/".Length;
                at = text.IndexOf("SELF:/", from, StringComparison.Ordinal);
            }
            result.Append(text, from, text.Length - from);
            return result.ToString();
        }

        private static IEnumerable<Dictionary<string, object>> Atoms(string sceneJson)
        {
            var scene = JsonLite.Parse(sceneJson) as Dictionary<string, object>;
            object atoms;
            if (scene == null || !scene.TryGetValue("atoms", out atoms) || !(atoms is List<object>))
                return Enumerable.Empty<Dictionary<string, object>>();
            return ((List<object>)atoms).OfType<Dictionary<string, object>>()
                .Where(a => string.Equals(Text(a, "type"), "Person", StringComparison.Ordinal));
        }

        private static string Text(Dictionary<string, object> o, string name)
        {
            object value;
            return o.TryGetValue(name, out value) && value != null ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : null;
        }

        /// <summary>Keeps a file or folder name legal: characters Windows refuses become "_".</summary>
        private static string Clean(string name)
        {
            var chars = (name ?? "").ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if ("<>:\"/\\|?*".IndexOf(chars[i]) >= 0 || chars[i] < ' ')
                    chars[i] = '_';
            }
            var clean = new string(chars).Trim().TrimEnd('.');
            return clean.Length == 0 ? "_" : clean;
        }
    }
}
