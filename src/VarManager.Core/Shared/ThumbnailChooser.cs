using System;
using System.Collections.Generic;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// Picks the image that represents a package: the .jpg of an appearance preset, or of a scene
    /// when there is no preset. A .jpg only counts when it sits next to its preset or scene with the
    /// same name, because textures are .jpg files too.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic over entry names, no System.IO, C# 7.3.</remarks>
    public static class ThumbnailChooser
    {
        private const string PresetFolder = "Custom/Atom/Person/Appearance/";
        private const string LegacyPresetFolder = "Saves/Person/appearance/";
        private const string SceneFolder = "Saves/scene/";

        /// <summary>
        /// The thumbnail entry for the package, or null if it has none. With <paramref name="item"/>
        /// (a preset or scene entry), that item's own .jpg is returned if it has one.
        /// </summary>
        public static string Choose(IEnumerable<string> entries, string item = null)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var jpgs = new List<string>();
            foreach (var raw in entries)
            {
                var entry = Normalize(raw);
                names.Add(entry);
                if (entry.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                    jpgs.Add(entry);
            }
            jpgs.Sort(StringComparer.OrdinalIgnoreCase);

            if (item != null)
            {
                var own = WithoutExtension(Normalize(item)) + ".jpg";
                return names.Contains(own) ? Find(jpgs, own) : null;
            }

            string scene = null;
            foreach (var jpg in jpgs)
            {
                var stem = WithoutExtension(jpg);
                if ((IsUnder(jpg, PresetFolder) && names.Contains(stem + ".vap"))
                    || (IsUnder(jpg, LegacyPresetFolder) && names.Contains(stem + ".json")))
                    return jpg;
                if (scene == null && IsUnder(jpg, SceneFolder) && names.Contains(stem + ".json"))
                    scene = jpg;
            }
            return scene;
        }

        private static string Find(List<string> jpgs, string name)
        {
            foreach (var jpg in jpgs)
            {
                if (string.Equals(jpg, name, StringComparison.OrdinalIgnoreCase))
                    return jpg;
            }
            return null;
        }

        private static string Normalize(string entry)
        {
            return entry.Replace('\\', '/').TrimStart('/');
        }

        private static bool IsUnder(string entry, string folder)
        {
            return entry.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        }

        private static string WithoutExtension(string entry)
        {
            var dot = entry.LastIndexOf('.');
            var slash = entry.LastIndexOf('/');
            return dot > slash ? entry.Substring(0, dot) : entry;
        }
    }
}
