using System;
using System.Collections.Generic;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>How the look browser orders looks. Int constants, not an enum: VaM's plugin compiler crashes on enums.</summary>
    public static class LookSort
    {
        /// <summary>Favorites first, then by rating, then by name.</summary>
        public const int Favorites = 0;

        public const int Name = 1;

        public const int Rating = 2;

        /// <summary>Largest first.</summary>
        public const int Size = 3;
    }

    /// <summary>What the look browser shows: search words, filters and the order (P2-1). Empty means everything installed.</summary>
    public sealed class LookQuery
    {
        /// <summary>Every word must appear in the creator, package or full name.</summary>
        public string Search = "";

        public bool FavoritesOnly;
        public bool NoPresetOnly;
        public bool MissingDependenciesOnly;

        /// <summary>Only looks with this tag; null or empty for any.</summary>
        public string Tag;

        /// <summary>Only looks in this collection; null or empty for any.</summary>
        public string Collection;

        /// <summary>Also show looks that aren't installed (only in the archive, or disabled).</summary>
        public bool IncludeNotInstalled;

        /// <summary>One of the <see cref="LookSort"/> constants.</summary>
        public int Sort = LookSort.Favorites;

        public bool IsEmpty
        {
            get
            {
                return string.IsNullOrEmpty((Search ?? "").Trim()) && !FavoritesOnly && !NoPresetOnly && !MissingDependenciesOnly
                    && string.IsNullOrEmpty(Tag) && string.IsNullOrEmpty(Collection) && !IncludeNotInstalled;
            }
        }
    }

    /// <summary>
    /// The look browser's search, filters and order (P2-1, docs/SPEC.md "Look browser"). Names, tags
    /// and collections match ignoring case, the way the desktop app treats them.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over <see cref="PluginLook"/>, C# 7.3.</remarks>
    public static class LookFilter
    {
        public static List<PluginLook> Apply(IEnumerable<PluginLook> looks, LookQuery query)
        {
            var words = (query.Search ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var shown = (looks ?? Enumerable.Empty<PluginLook>()).Where(look =>
                (query.IncludeNotInstalled || look.Installed)
                && words.All(w => Contains(look.Creator, w) || Contains(look.Package, w) || Contains(look.FullName, w))
                && (!query.FavoritesOnly || look.Favorite)
                && (!query.NoPresetOnly || look.NeedsPreset)
                && (!query.MissingDependenciesOnly || look.MissingDependencies.Count > 0)
                && (string.IsNullOrEmpty(query.Tag) || look.Tags.Any(t => Same(t, query.Tag)))
                && (string.IsNullOrEmpty(query.Collection) || look.Collections.Any(c => Same(c, query.Collection))));
            return Order(shown, query.Sort).ToList();
        }

        /// <summary>The page of <paramref name="looks"/> to show, and how many pages there are, for a grid of <paramref name="pageSize"/> tiles.</summary>
        public static List<PluginLook> Page(IList<PluginLook> looks, int page, int pageSize, out int pages)
        {
            pageSize = Math.Max(1, pageSize);
            pages = Math.Max(1, (looks.Count + pageSize - 1) / pageSize);
            page = Math.Min(Math.Max(0, page), pages - 1);
            return looks.Skip(page * pageSize).Take(pageSize).ToList();
        }

        /// <summary>"12 of 340 looks" or "340 looks".</summary>
        public static string Summary(int shown, int total)
        {
            var noun = total == 1 ? "look" : "looks";
            return shown == total ? total + " " + noun : shown + " of " + total + " " + noun;
        }

        private static IEnumerable<PluginLook> Order(IEnumerable<PluginLook> looks, int sort)
        {
            switch (sort)
            {
                case LookSort.Name:
                    return looks.OrderBy(l => l.FullName ?? "", StringComparer.OrdinalIgnoreCase);
                case LookSort.Rating:
                    return looks.OrderByDescending(l => l.Rating).ThenBy(l => l.FullName ?? "", StringComparer.OrdinalIgnoreCase);
                case LookSort.Size:
                    return looks.OrderByDescending(l => l.Size).ThenBy(l => l.FullName ?? "", StringComparer.OrdinalIgnoreCase);
                default:
                    return looks.OrderByDescending(l => l.Favorite).ThenByDescending(l => l.Rating).ThenBy(l => l.FullName ?? "", StringComparer.OrdinalIgnoreCase);
            }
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
