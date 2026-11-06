using System;
using System.Collections.Generic;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// The missing dependencies to ask VaM's Hub downloader for (P6-3): the ones the archive doesn't
    /// hold, as names the Hub knows. An exact version stays as it is; "min12" becomes "latest", as
    /// the Hub only serves exact versions and the newest one.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic, C# 7.3.</remarks>
    public static class HubList
    {
        public static List<string> Names(IEnumerable<string> references)
        {
            var names = new List<string>();
            foreach (var reference in references ?? Enumerable.Empty<string>())
            {
                PackageReference parsed;
                string error;
                if (!PackageReference.TryParse(reference, out parsed, out error))
                    continue;
                var name = parsed.Kind == ReferenceKind.Exact ? reference : parsed.PackageId + ".latest";
                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    names.Add(name);
            }
            return names;
        }

        /// <summary>One name per line, to copy into VaM's Hub search or a browser.</summary>
        public static string Text(IEnumerable<string> names)
        {
            return string.Join("\n", (names ?? Enumerable.Empty<string>()).ToArray());
        }
    }
}
