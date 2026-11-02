using System.Globalization;

namespace VarManager.App;

/// <summary>Display formatting shared by the views.</summary>
public static class Formatting
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>1 decimal above KB, e.g. "186 MB", "1.2 GB" (1024-based, like Explorer).</summary>
    public static string Bytes(long? bytes)
    {
        if (bytes is null)
            return "";

        double value = bytes.Value;
        var unit = 0;
        while (Math.Abs(value) >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        var format = unit == 0 || value >= 100 ? "0" : "0.#";
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + Units[unit];
    }

    /// <summary>
    /// Initials for a placeholder: the first letters of the first two words of the creator name,
    /// where CamelCase and separators split words ("AcidBubbles" → "AB", "vamX_team" → "VX", "Driftwood" → "D").
    /// </summary>
    public static string Initials(string? creator)
    {
        if (string.IsNullOrWhiteSpace(creator))
            return "?";
        var initials = new System.Text.StringBuilder(2);
        char previous = ' ';
        foreach (var c in creator)
        {
            var startsWord = char.IsLetterOrDigit(c)
                && (!char.IsLetterOrDigit(previous) || (char.IsUpper(c) && char.IsLower(previous)));
            if (startsWord)
            {
                initials.Append(char.ToUpperInvariant(c));
                if (initials.Length == 2)
                    break;
            }
            previous = c;
        }
        return initials.Length == 0 ? "?" : initials.ToString();
    }

    /// <summary>First and last few characters of a SHA-256, e.g. "9f2c…e1a4".</summary>
    public static string ShortHash(string? sha256) =>
        string.IsNullOrEmpty(sha256) || sha256.Length <= 12 ? sha256 ?? "" : $"{sha256[..4]}…{sha256[^4..]}";
}
