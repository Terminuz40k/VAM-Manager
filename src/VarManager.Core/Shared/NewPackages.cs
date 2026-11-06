using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// Packages VaM has that the exported index doesn't know yet (P2-4): added to AddonPackages since
    /// Var Manager's last Refresh. Names match ignoring case, like VaM.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic, C# 7.3. The plugin asks VaM for its packages.</remarks>
    public static class NewPackages
    {
        /// <summary>
        /// The full name in a path or uid VaM reports: "AddonPackages/Sub/Kestrel.Hana.1.var" and
        /// "Kestrel.Hana.1" both give "Kestrel.Hana.1"; null for anything that isn't a package name.
        /// </summary>
        public static string FullName(string pathOrUid)
        {
            var name = (pathOrUid ?? "").Replace('\\', '/');
            var colon = name.IndexOf(":/", StringComparison.Ordinal);
            if (colon >= 0)
                name = name.Substring(0, colon);
            name = name.Substring(name.LastIndexOf('/') + 1);
            if (name.EndsWith(".var", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);
            PackageName parsed;
            string error;
            return PackageName.TryParseFullName(name, out parsed, out error) ? parsed.FullName : null;
        }

        /// <summary>The packages in <paramref name="vamPackages"/> that the index doesn't list as installed, sorted.</summary>
        public static List<string> Find(IEnumerable<string> vamPackages, PluginIndex index)
        {
            var known = new HashSet<string>(index.InstalledPackages, StringComparer.OrdinalIgnoreCase);
            return (vamPackages ?? Enumerable.Empty<string>())
                .Select(FullName)
                .Where(n => n != null && !known.Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>The notice for the status line; empty when there is nothing new.</summary>
        public static string Notice(int count)
        {
            if (count <= 0)
                return "";
            return (count == 1 ? "1 new package" : count.ToString("N0", CultureInfo.InvariantCulture) + " new packages")
                + " since Var Manager's last Refresh. Press Refresh in Var Manager to see them here.";
        }
    }
}
