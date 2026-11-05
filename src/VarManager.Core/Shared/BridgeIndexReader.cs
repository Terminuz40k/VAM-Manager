using System;
using System.Collections.Generic;
using System.Globalization;

namespace VarManager.Core.Shared
{
    /// <summary>One look from the desktop app's index.json (docs/bridge.md), as the plugin uses it.</summary>
    public sealed class PluginLook
    {
        public string FullName;
        public string PackageId;
        public string Creator;
        public string Package;
        public int Version;
        public bool Installed;
        public bool Disabled;
        public long Size;
        public string LookReason;
        public string LookOverride;
        public int AppearancePresets;
        public List<PluginScene> Scenes = new List<PluginScene>();
        public List<string> Dependencies = new List<string>();
        public List<string> MissingDependencies = new List<string>();
        public List<string> RestorableFromArchive = new List<string>();
        public bool Favorite;
        public int Rating;
        public List<string> Tags = new List<string>();
        public List<string> Collections = new List<string>();

        /// <summary>True when the look ships no appearance preset (the plugin can make one).</summary>
        public bool NeedsPreset
        {
            get { return AppearancePresets == 0; }
        }
    }

    /// <summary>A scene in a look; <see cref="Persons"/> is -1 when the desktop app couldn't read it.</summary>
    public sealed class PluginScene
    {
        public string Path;
        public int Persons;
    }

    /// <summary>The whole index, or why it couldn't be read.</summary>
    public sealed class PluginIndex
    {
        public int SchemaVersion;
        public string ExportedAt;
        public List<PluginLook> Looks = new List<PluginLook>();
        public List<string> Tags = new List<string>();
        public List<string> Collections = new List<string>();

        /// <summary>Full names of every package in AddonPackages when the index was exported (P2-4).</summary>
        public List<string> InstalledPackages = new List<string>();

        /// <summary>False for an index from a desktop app too old to list <see cref="InstalledPackages"/>.</summary>
        public bool ListsInstalledPackages;

        /// <summary>Null when the index was read; otherwise a reason to show the user.</summary>
        public string Error;
    }

    /// <summary>
    /// Reads the desktop app's index.json for the plugin (P1). Forgiving like VaM: numbers and
    /// booleans may be strings, missing fields get defaults. A schema newer than this reader knows is
    /// refused with a message, never guessed at.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over a string, no System.IO, C# 7.3.</remarks>
    public static class BridgeIndexReader
    {
        public const int SupportedSchemaVersion = 1;

        public static PluginIndex Parse(string json)
        {
            var index = new PluginIndex();
            Dictionary<string, object> root;
            try
            {
                root = JsonLite.Parse(json) as Dictionary<string, object>;
            }
            catch (FormatException e)
            {
                index.Error = "Var Manager's index couldn't be read: " + e.Message;
                return index;
            }
            if (root == null)
            {
                index.Error = "Var Manager's index isn't a JSON object.";
                return index;
            }

            index.SchemaVersion = Int(root, "schemaVersion");
            if (index.SchemaVersion > SupportedSchemaVersion)
            {
                index.Error = "Var Manager's index is newer than this plugin. Update the plugin.";
                return index;
            }
            index.ExportedAt = Text(root, "exportedAt");
            index.Tags = Strings(root, "tags");
            index.Collections = Strings(root, "collections");
            index.ListsInstalledPackages = root.ContainsKey("installedPackages");
            index.InstalledPackages = Strings(root, "installedPackages");
            foreach (var item in List(root, "looks"))
            {
                var o = item as Dictionary<string, object>;
                if (o != null)
                    index.Looks.Add(Look(o));
            }
            return index;
        }

        private static PluginLook Look(Dictionary<string, object> o)
        {
            var look = new PluginLook
            {
                FullName = Text(o, "fullName"),
                PackageId = Text(o, "packageId"),
                Creator = Text(o, "creator"),
                Package = Text(o, "package"),
                Version = Int(o, "version"),
                Installed = Bool(o, "installed"),
                Disabled = Bool(o, "disabled"),
                Size = (long)Number(o, "size"),
                LookReason = Text(o, "lookReason"),
                LookOverride = Text(o, "lookOverride"),
                AppearancePresets = Int(o, "appearancePresets"),
                Dependencies = Strings(o, "dependencies"),
                MissingDependencies = Strings(o, "missingDependencies"),
                RestorableFromArchive = Strings(o, "restorableFromArchive"),
                Favorite = Bool(o, "favorite"),
                Rating = Int(o, "rating"),
                Tags = Strings(o, "tags"),
                Collections = Strings(o, "collections"),
            };
            foreach (var item in List(o, "scenes"))
            {
                var s = item as Dictionary<string, object>;
                if (s == null)
                    continue;
                object persons;
                var known = s.TryGetValue("persons", out persons) && persons != null;
                look.Scenes.Add(new PluginScene { Path = Text(s, "path"), Persons = known ? Int(s, "persons") : -1 });
            }
            return look;
        }

        private static string Text(Dictionary<string, object> o, string name)
        {
            object value;
            if (!o.TryGetValue(name, out value) || value == null)
                return null;
            return value is double ? ((double)value).ToString(CultureInfo.InvariantCulture) : value.ToString();
        }

        private static double Number(Dictionary<string, object> o, string name)
        {
            object value;
            if (!o.TryGetValue(name, out value) || value == null)
                return 0;
            if (value is double)
                return (double)value;
            double parsed;
            return double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }

        private static int Int(Dictionary<string, object> o, string name)
        {
            return (int)Number(o, name);
        }

        private static bool Bool(Dictionary<string, object> o, string name)
        {
            object value;
            if (!o.TryGetValue(name, out value) || value == null)
                return false;
            if (value is bool)
                return (bool)value;
            return string.Equals(value.ToString(), "true", StringComparison.OrdinalIgnoreCase);
        }

        private static List<object> List(Dictionary<string, object> o, string name)
        {
            object value;
            return o.TryGetValue(name, out value) && value is List<object> ? (List<object>)value : new List<object>();
        }

        private static List<string> Strings(Dictionary<string, object> o, string name)
        {
            var result = new List<string>();
            foreach (var item in List(o, name))
            {
                if (item != null)
                    result.Add(item.ToString());
            }
            return result;
        }
    }
}
