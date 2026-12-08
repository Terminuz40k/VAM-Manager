using System;
using System.Text;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// Text from the user shown in the plugin's UI (D16-2 notes). VaM's text fields read Unity rich
    /// text, so a note holding "&lt;b&gt;" or "&lt;size=200&gt;" would change how the panel looks.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over strings, C# 7.3, ASCII only.</remarks>
    public static class PluginText
    {
        /// <summary>Longest note the look detail shows; longer ones are cut with an ellipsis.</summary>
        public const int MaxNoteLength = 500;

        private const char ZeroWidthSpace = '\u200B';
        private const string Ellipsis = "\u2026";

        /// <summary>
        /// The text as plain text for a rich-text field: a zero-width space after every "&lt;" stops
        /// Unity reading tags, and text over <paramref name="maxLength"/> characters is cut with "\u2026".
        /// Null or blank gives "".
        /// </summary>
        public static string Plain(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Trim().Length == 0)
                return "";
            var value = text.Trim();
            if (maxLength > 0 && value.Length > maxLength)
            {
                var cut = maxLength;
                // Don't split a surrogate pair.
                if (char.IsHighSurrogate(value[cut - 1]))
                    cut--;
                value = value.Substring(0, cut).TrimEnd() + Ellipsis;
            }
            var result = new StringBuilder(value.Length + 8);
            foreach (var c in value)
            {
                result.Append(c);
                if (c == '<')
                    result.Append(ZeroWidthSpace);
            }
            return result.ToString();
        }

        /// <summary>A look's note for the detail panel, escaped and capped at <see cref="MaxNoteLength"/>.</summary>
        public static string Note(string note)
        {
            return Plain(note, MaxNoteLength);
        }
    }
}
