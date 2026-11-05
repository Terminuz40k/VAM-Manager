using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace VarManager.Core.Shared
{
    /// <summary>Where a dependency stands. Int constants, not an enum: VaM's plugin compiler crashes on enums.</summary>
    public static class DependencyState
    {
        public const int Installed = 0;

        /// <summary>Missing, but the archive holds a package for it (restore from archive).</summary>
        public const int InArchive = 1;

        /// <summary>Missing and not in the archive: only the Hub or the creator has it.</summary>
        public const int Missing = 2;
    }

    /// <summary>One line of a look's dependency list.</summary>
    public sealed class LookDependency
    {
        public string Reference;
        public int State;

        /// <summary>True for a dependency the look lists in its own meta.json; false for one deeper down.</summary>
        public bool Direct;
    }

    /// <summary>
    /// A look's dependencies, installed or missing, and what the archive holds (P6-1), from the
    /// index the desktop app exports. References match ignoring case.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over <see cref="PluginLook"/>, C# 7.3.</remarks>
    public static class LookDependencies
    {
        /// <summary>Direct dependencies first, in meta.json order, then missing ones deeper down.</summary>
        public static List<LookDependency> For(PluginLook look)
        {
            var missing = new HashSet<string>(look.MissingDependencies, StringComparer.OrdinalIgnoreCase);
            var archive = new HashSet<string>(look.RestorableFromArchive, StringComparer.OrdinalIgnoreCase);
            var direct = new HashSet<string>(look.Dependencies, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<LookDependency>();
            foreach (var reference in look.Dependencies.Concat(look.MissingDependencies))
            {
                if (string.IsNullOrEmpty(reference) || !seen.Add(reference))
                    continue;
                var state = !missing.Contains(reference) ? DependencyState.Installed
                    : archive.Contains(reference) ? DependencyState.InArchive : DependencyState.Missing;
                result.Add(new LookDependency { Reference = reference, State = state, Direct = direct.Contains(reference) });
            }
            return result;
        }

        /// <summary>Missing dependencies the look lists itself: the ones a strip can remove.</summary>
        public static List<string> Strippable(PluginLook look)
        {
            return For(look).Where(d => d.Direct && d.State != DependencyState.Installed).Select(d => d.Reference).ToList();
        }

        /// <summary>Missing dependencies the archive doesn't hold: the ones to get from the Hub (P6-3).</summary>
        public static List<string> NotInArchive(PluginLook look)
        {
            return For(look).Where(d => d.State == DependencyState.Missing).Select(d => d.Reference).ToList();
        }

        /// <summary>The dependency block of the look's detail.</summary>
        public static string Text(PluginLook look)
        {
            var all = For(look);
            if (all.Count == 0)
                return "Dependencies: none";
            var missing = all.Count(d => d.State != DependencyState.Installed);
            var text = new StringBuilder("Dependencies: ").Append(look.Dependencies.Count);
            text.Append(missing == 0 ? ", all installed" : ", " + missing + " missing");
            foreach (var dependency in all)
            {
                text.Append("\n  ").Append(StateText(dependency.State)).Append("  ").Append(dependency.Reference);
                if (!dependency.Direct)
                    text.Append(" (needed by a dependency)");
            }
            return text.ToString();
        }

        public static string StateText(int state)
        {
            switch (state)
            {
                case DependencyState.InArchive:
                    return "Missing, in archive:";
                case DependencyState.Missing:
                    return "Missing, not in archive:";
                default:
                    return "Installed:";
            }
        }
    }
}
