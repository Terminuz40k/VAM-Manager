using System;
using System.Collections.Generic;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// Finds package references in the text of a scene, preset or script list: every
    /// "Creator.Package.Version:/path" inside a JSON string (or on a line of a .cslist), with the
    /// version an exact number, "latest" or "minN". "SELF:/" and plain paths are not package
    /// references and are skipped.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic, no System.IO, C# 7.3.</remarks>
    public static class ReferenceScanner
    {
        private const string Separator = ":/";

        /// <summary>The distinct references in <paramref name="text"/>, in the order first found.</summary>
        public static List<PackageReference> Find(string text)
        {
            var found = new List<PackageReference>();
            if (string.IsNullOrEmpty(text))
                return found;

            var seen = new HashSet<PackageReference>();
            var at = text.IndexOf(Separator, StringComparison.Ordinal);
            while (at > 0)
            {
                var start = TokenStart(text, at);
                if (start < at)
                {
                    PackageReference reference;
                    string error;
                    var token = text.Substring(start, at - start);
                    if (PackageReference.TryParse(token, out reference, out error) && seen.Add(reference))
                        found.Add(reference);
                }
                at = text.IndexOf(Separator, at + Separator.Length, StringComparison.Ordinal);
            }
            return found;
        }

        /// <summary>
        /// Every use of a package in <paramref name="text"/>: the reference and the path after ":/"
        /// (up to the closing quote or the end of the line), distinct, in the order first found.
        /// </summary>
        public static List<KeyValuePair<PackageReference, string>> FindUses(string text)
        {
            var found = new List<KeyValuePair<PackageReference, string>>();
            if (string.IsNullOrEmpty(text))
                return found;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var at = text.IndexOf(Separator, StringComparison.Ordinal);
            while (at > 0)
            {
                var start = TokenStart(text, at);
                if (start < at)
                {
                    PackageReference reference;
                    string error;
                    if (PackageReference.TryParse(text.Substring(start, at - start), out reference, out error))
                    {
                        var pathStart = at + Separator.Length;
                        var end = pathStart;
                        while (end < text.Length && text[end] != '"' && text[end] != '\n' && text[end] != '\r')
                            end++;
                        var path = text.Substring(pathStart, end - pathStart);
                        if (seen.Add(reference + ":/" + path))
                            found.Add(new KeyValuePair<PackageReference, string>(reference, path));
                    }
                }
                at = text.IndexOf(Separator, at + Separator.Length, StringComparison.Ordinal);
            }
            return found;
        }

        /// <summary>
        /// Walks back from the ":" to the start of the token: the opening quote of the JSON string,
        /// or the start of the line. Creator names can contain spaces, so a space doesn't end it.
        /// </summary>
        private static int TokenStart(string text, int colon)
        {
            var i = colon - 1;
            while (i >= 0)
            {
                var c = text[i];
                if (c == '"' || c == '\n' || c == '\r' || c == '\t' || c == '\'' || c == '/' || c == '\\' || c == ':' || c == ',' || c == '{' || c == '[')
                    break;
                i--;
            }
            return i + 1;
        }
    }
}
