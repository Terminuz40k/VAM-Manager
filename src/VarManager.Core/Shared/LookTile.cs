using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VarManager.Core.Shared
{
    /// <summary>Where a look's appearance preset comes from. Int constants, not an enum: VaM's plugin compiler crashes on enums.</summary>
    public static class PresetKind
    {
        public const int None = 0;

        /// <summary>The package ships one.</summary>
        public const int Shipped = 1;

        /// <summary>The plugin generated one (P4) into Custom/Atom/Person/Appearance/Creator/Package.</summary>
        public const int Generated = 2;
    }

    /// <summary>
    /// What a tile in the look browser shows (P2-2, docs/SPEC.md "Look browser"): its image, its label
    /// and its badges.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic, C# 7.3. The plugin lists the files and loads the image.</remarks>
    public static class LookTile
    {
        /// <summary>Tiles per page: few enough that a page of thumbnails loads at once.</summary>
        public const int PageSize = 8;

        /// <summary>The package folders the image can come from, for the plugin to list.</summary>
        public static readonly string[] ImageFolders = { "Custom/Atom/Person/Appearance", "Saves/Person/appearance", "Saves/scene" };

        /// <summary>
        /// Images to try for <paramref name="look"/>, best first, as VaM paths ("Creator.Package.1:/Saves/scene/A.jpg"):
        /// the one <see cref="ThumbnailChooser"/> picks from <paramref name="entries"/> (a preset's .jpg, else a
        /// scene's), then each scene's .jpg in case the package's files couldn't be listed. The plugin uses the
        /// first that exists.
        /// </summary>
        public static List<string> Images(PluginLook look, IEnumerable<string> entries)
        {
            var result = new List<string>();
            var prefix = look.FullName + ":/";
            var chosen = entries == null ? null : ThumbnailChooser.Choose(entries);
            if (chosen != null)
                result.Add(prefix + chosen);
            foreach (var scene in look.Scenes)
            {
                if (string.IsNullOrEmpty(scene.Path))
                    continue;
                var dot = scene.Path.LastIndexOf('.');
                var jpg = prefix + (dot > scene.Path.LastIndexOf('/') ? scene.Path.Substring(0, dot) : scene.Path) + ".jpg";
                if (!result.Contains(jpg))
                    result.Add(jpg);
            }
            return result;
        }

        /// <summary>
        /// A listed file as a package entry: "Creator.Package.1:/Saves/scene/A.jpg" becomes
        /// "Saves/scene/A.jpg"; a path without the package prefix is returned as it is.
        /// </summary>
        public static string Entry(string path)
        {
            var normalized = (path ?? "").Replace('\\', '/');
            var at = normalized.IndexOf(":/", StringComparison.Ordinal);
            return at >= 0 ? normalized.Substring(at + 2) : normalized;
        }

        /// <summary>"Kestrel · Hana · v1"</summary>
        public static string Label(PluginLook look)
        {
            return look.Creator + " \u00b7 " + look.Package + " \u00b7 v" + look.Version.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The preset badge: which kind of appearance preset the look has.</summary>
        public static string PresetBadge(int kind)
        {
            switch (kind)
            {
                case PresetKind.Shipped:
                    return "Preset";
                case PresetKind.Generated:
                    return "Generated preset";
                default:
                    return "No preset";
            }
        }

        /// <summary>The look's preset kind: shipped wins over generated.</summary>
        public static int Preset(PluginLook look, bool generated)
        {
            if (look.AppearancePresets > 0)
                return PresetKind.Shipped;
            return generated ? PresetKind.Generated : PresetKind.None;
        }

        /// <summary>"Dependencies OK" or "3 missing".</summary>
        public static string DependencyBadge(PluginLook look)
        {
            var missing = look.MissingDependencies.Count;
            return missing == 0 ? "Dependencies OK" : missing.ToString(CultureInfo.InvariantCulture) + " missing";
        }

        /// <summary>The whole tile text: label on the first line, then favorite, stars and badges.</summary>
        public static string Text(PluginLook look, int presetKind)
        {
            var text = new StringBuilder(Label(look));
            text.Append('\n');
            if (look.Favorite)
                text.Append("\u2665 ");
            if (look.Rating > 0)
                text.Append(new string('\u2605', Math.Min(5, look.Rating))).Append(' ');
            text.Append(PresetBadge(presetKind)).Append(" \u00b7 ").Append(DependencyBadge(look));
            if (!look.Installed)
                text.Append(look.Disabled ? " \u00b7 Disabled" : " \u00b7 Archive only");
            return text.ToString();
        }

        /// <summary>"Page 2 of 14"</summary>
        public static string PageText(int page, int pages)
        {
            return "Page " + (page + 1).ToString(CultureInfo.InvariantCulture) + " of " + Math.Max(1, pages).ToString(CultureInfo.InvariantCulture);
        }
    }
}
