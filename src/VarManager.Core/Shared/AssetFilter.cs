using System;
using System.Collections.Generic;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>How the asset panel orders items. Int constants, not an enum: VaM's plugin compiler crashes on enums.</summary>
    public static class AssetSort
    {
        public const int Name = 0;

        public const int Creator = 1;

        /// <summary>Most used first.</summary>
        public const int Uses = 2;
    }

    /// <summary>What the asset panel shows (P7-2). Empty means every hair and clothing item outside looks.</summary>
    public sealed class AssetQuery
    {
        /// <summary>Every word must appear in the name, creator, package or a tag.</summary>
        public string Search = "";

        /// <summary>"hair", "clothing", or null or empty for both.</summary>
        public string Kind;

        /// <summary>"female", "male", or null or empty for both, as in the desktop app.</summary>
        public string Gender;

        /// <summary>Also show items bundled in looks.</summary>
        public bool IncludeLooks;

        /// <summary>One of the <see cref="AssetSort"/> constants.</summary>
        public int Sort = AssetSort.Name;
    }

    /// <summary>
    /// The plugin's asset panel (P7-2, docs/SPEC.md "VaM plugin", Assets): search, filters, order and
    /// what a tile says. The same rules as the desktop app's Assets section (D15-3).
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over <see cref="PluginAsset"/>, C# 7.3.</remarks>
    public static class AssetFilter
    {
        /// <summary>Tiles per page, as in the look browser.</summary>
        public const int PageSize = 8;

        /// <summary>" &#183; " between the parts of a subtitle.</summary>
        private static readonly string Dot = " " + (char)0xB7 + " ";

        public static List<PluginAsset> Apply(IEnumerable<PluginAsset> assets, AssetQuery query)
        {
            var words = (query.Search ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var shown = (assets ?? Enumerable.Empty<PluginAsset>()).Where(a =>
                a != null
                && (query.IncludeLooks || !a.InLook)
                && (string.IsNullOrEmpty(query.Kind) || Same(a.Kind, query.Kind))
                && (string.IsNullOrEmpty(query.Gender) || Same(a.Gender, query.Gender))
                && words.All(w => Matches(a, w)));
            return Order(shown, query.Sort).ToList();
        }

        /// <summary>The item's name, or its file name without ".vam" when it has none.</summary>
        public static string Name(PluginAsset asset)
        {
            if (!string.IsNullOrEmpty(asset.Name) && asset.Name.Trim().Length > 0)
                return asset.Name.Trim();
            var path = asset.Path ?? asset.Id ?? "";
            var file = path.Substring(path.LastIndexOf('/') + 1);
            return file.EndsWith(".vam", StringComparison.OrdinalIgnoreCase) ? file.Substring(0, file.Length - 4) : file;
        }

        /// <summary>
        /// What the item is (R1-11): "Hair" or "Clothing", or "Hair (bundled)" and "Clothing (bundled)"
        /// for an item bundled in a look.
        /// </summary>
        public static string Label(PluginAsset asset)
        {
            return (asset.IsHair ? "Hair" : "Clothing") + (asset.InLook ? " (bundled)" : "");
        }

        /// <summary>"Hair · Female · Gale": the label, gender when known, creator when known.</summary>
        public static string Subtitle(PluginAsset asset)
        {
            var parts = new List<string> { Label(asset) };
            if (!string.IsNullOrEmpty(asset.Gender))
                parts.Add(Capitalize(asset.Gender));
            if (!string.IsNullOrEmpty(asset.Creator))
                parts.Add(asset.Creator);
            return string.Join(Dot, parts.ToArray());
        }

        /// <summary>A tile's text: the name, then the subtitle.</summary>
        public static string TileText(PluginAsset asset)
        {
            return Name(asset) + "\n" + Subtitle(asset);
        }

        /// <summary>
        /// Why <paramref name="asset"/> can't go on a Person, or null when it can (P7-3): VaM keeps
        /// female and male hair and clothing apart, so a female item doesn't fit a male Person.
        /// </summary>
        public static string WearProblem(PluginAsset asset, bool personIsMale)
        {
            if (string.IsNullOrEmpty(asset.Gender))
                return null;
            var itemIsMale = string.Equals(asset.Gender, "male", StringComparison.OrdinalIgnoreCase);
            if (itemIsMale == personIsMale)
                return null;
            return Name(asset) + " is " + (itemIsMale ? "male" : "female") + " " + (asset.IsHair ? "hair" : "clothing")
                + "; the Person is " + (personIsMale ? "male" : "female") + ".";
        }

        /// <summary>"12 of 340 items" or "340 items".</summary>
        public static string Summary(int shown, int total)
        {
            var noun = total == 1 ? "item" : "items";
            return shown == total ? total + " " + noun : shown + " of " + total + " " + noun;
        }

        /// <summary>The page of <paramref name="assets"/> to show, and how many pages there are.</summary>
        public static List<PluginAsset> Page(IList<PluginAsset> assets, int page, int pageSize, out int pages)
        {
            pageSize = Math.Max(1, pageSize);
            pages = Math.Max(1, (assets.Count + pageSize - 1) / pageSize);
            page = Math.Min(Math.Max(0, page), pages - 1);
            return assets.Skip(page * pageSize).Take(pageSize).ToList();
        }

        private static bool Matches(PluginAsset a, string word)
        {
            return Contains(Name(a), word) || Contains(a.Creator, word) || Contains(a.Package, word)
                || a.Tags.Any(t => Contains(t, word));
        }

        private static IEnumerable<PluginAsset> Order(IEnumerable<PluginAsset> assets, int sort)
        {
            switch (sort)
            {
                case AssetSort.Creator:
                    return assets.OrderBy(a => a.Creator ?? "", StringComparer.OrdinalIgnoreCase).ThenBy(a => Name(a), StringComparer.OrdinalIgnoreCase);
                case AssetSort.Uses:
                    return assets.OrderByDescending(a => a.Uses).ThenBy(a => Name(a), StringComparer.OrdinalIgnoreCase);
                default:
                    return assets.OrderBy(a => Name(a), StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id ?? "", StringComparer.OrdinalIgnoreCase);
            }
        }

        private static string Capitalize(string text)
        {
            return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1).ToLowerInvariant();
        }

        private static bool Contains(string text, string word)
        {
            return text != null && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
