using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>One VaM character and the UV set its mesh uses, as the plugin read it from VaM (T8-3).</summary>
    public sealed class CharacterUvSet
    {
        /// <summary>The character's name in VaM's Character list ("Lexi", "Female 3").</summary>
        public string Character;

        /// <summary>The UV set name as VaM has it (DAZCharacter.UVname), for example "UV: Base Female".</summary>
        public string UvSet;

        /// <summary>"female" or "male"; empty when not known.</summary>
        public string Gender;
    }

    /// <summary>
    /// Which UV set each VaM character uses (T8-3, docs/bridge.md "characters.json"). No preset or scene
    /// records it (docs/phase2/SPEC.md 12.1), so the plugin reads it from VaM's own characters and
    /// writes it to the bridge folder; the desktop app keeps a copy in app data. Nothing here is
    /// hardcoded: every pair comes from a VaM on this machine.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over text and lists, no System.IO, C# 7.3.</remarks>
    public static class CharacterUvSets
    {
        public const int SchemaVersion = 1;
        public const string FileName = "characters.json";
        public const string Female = "female";
        public const string Male = "male";

        /// <summary>Saves/PluginData/VarManager/characters.json: written by the plugin, read by the desktop app.</summary>
        public static string FilePath
        {
            get { return PluginQueue.Folder + "/" + FileName; }
        }

        /// <summary>
        /// A UV set name without VaM's "UV:" prefix and surrounding spaces: "UV: Base Female" and
        /// "Base Female" are the same set. Empty for null.
        /// </summary>
        public static string Normalize(string uvSet)
        {
            var text = (uvSet ?? "").Trim();
            if (text.StartsWith("UV:", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(3).Trim();
            return text;
        }

        /// <summary>True when both name the same UV set (<see cref="Normalize"/>, case ignored) and neither is empty.</summary>
        public static bool Same(string a, string b)
        {
            var x = Normalize(a);
            var y = Normalize(b);
            return x.Length > 0 && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The characters known to use <paramref name="uvSet"/>, by name (case ignored, then ordinal),
        /// each once. Empty when none is known.
        /// </summary>
        public static List<string> CharactersFor(IEnumerable<CharacterUvSet> known, string uvSet)
        {
            return CharactersFor(known, uvSet, null);
        }

        /// <summary>
        /// The characters of <paramref name="gender"/> ("female" or "male"; null or empty for any) known
        /// to use <paramref name="uvSet"/>, by name. A character whose gender isn't known matches any.
        /// </summary>
        public static List<string> CharactersFor(IEnumerable<CharacterUvSet> known, string uvSet, string gender)
        {
            var wanted = (gender ?? "").Trim();
            return (known ?? Enumerable.Empty<CharacterUvSet>())
                .Where(c => c != null && !string.IsNullOrEmpty(c.Character) && Same(c.UvSet, uvSet))
                .Where(c => wanted.Length == 0 || string.IsNullOrEmpty(c.Gender) || string.Equals(c.Gender.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Character)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ThenBy(n => n, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// The character to use for a look made for <paramref name="uvSet"/>: the first of
        /// <see cref="CharactersFor"/>, so the same list always gives the same choice. Null when no
        /// known character uses that UV set.
        /// </summary>
        public static string Pick(IEnumerable<CharacterUvSet> known, string uvSet)
        {
            return CharactersFor(known, uvSet).FirstOrDefault();
        }

        /// <summary>
        /// The pairs as the bridge file: one entry per character (the last given wins), sorted by name,
        /// so the same characters give the same text apart from <paramref name="writtenAt"/>.
        /// </summary>
        public static string ToJson(IEnumerable<CharacterUvSet> characters, string writtenAt)
        {
            var byName = new Dictionary<string, CharacterUvSet>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in characters ?? Enumerable.Empty<CharacterUvSet>())
            {
                if (c != null && !string.IsNullOrEmpty(c.Character))
                    byName[c.Character] = c;
            }
            var list = new List<object>();
            foreach (var c in byName.Values.OrderBy(c => c.Character, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Character, StringComparer.Ordinal))
            {
                var entry = new Dictionary<string, object>();
                entry["character"] = c.Character;
                entry["uvSet"] = c.UvSet ?? "";
                entry["gender"] = c.Gender ?? "";
                list.Add(entry);
            }
            var root = new Dictionary<string, object>();
            root["schemaVersion"] = SchemaVersion.ToString(CultureInfo.InvariantCulture);
            root["app"] = "Var Manager plugin";
            root["writtenAt"] = writtenAt ?? "";
            root["characters"] = list;
            return JsonLite.Write(root);
        }

        /// <summary>
        /// Reads the bridge file leniently (BOM, comments, trailing commas, numbers as strings). Entries
        /// without a character name are skipped. A newer schema version, or text that isn't the file,
        /// gives an empty list and the reason in <paramref name="error"/>.
        /// </summary>
        public static List<CharacterUvSet> Parse(string text, out string error)
        {
            string writtenAt;
            return Parse(text, out error, out writtenAt);
        }

        /// <summary>As <see cref="Parse(string, out string)"/>, also giving the file's <c>writtenAt</c> (empty when it has none).</summary>
        public static List<CharacterUvSet> Parse(string text, out string error, out string writtenAt)
        {
            error = null;
            writtenAt = "";
            var result = new List<CharacterUvSet>();
            Dictionary<string, object> root;
            try
            {
                root = JsonLite.Parse(text) as Dictionary<string, object>;
            }
            catch (FormatException e)
            {
                error = FileName + " isn't valid JSON: " + e.Message;
                return result;
            }
            if (root == null)
            {
                error = FileName + " doesn't hold a JSON object.";
                return result;
            }
            object version;
            if (root.TryGetValue("schemaVersion", out version) && version != null)
            {
                double number;
                if (double.TryParse(Convert.ToString(version, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out number) && number > SchemaVersion)
                {
                    error = FileName + " is from a newer Var Manager plugin (schema " + Convert.ToString(version, CultureInfo.InvariantCulture) + "); update the desktop app.";
                    return result;
                }
            }
            writtenAt = Text(root, "writtenAt") ?? "";
            object characters;
            if (!root.TryGetValue("characters", out characters) || !(characters is List<object>))
                return result;
            foreach (var item in ((List<object>)characters).OfType<Dictionary<string, object>>())
            {
                var name = Text(item, "character");
                if (string.IsNullOrEmpty(name))
                    continue;
                result.Add(new CharacterUvSet { Character = name, UvSet = Text(item, "uvSet") ?? "", Gender = Text(item, "gender") ?? "" });
            }
            return result;
        }

        private static string Text(Dictionary<string, object> o, string name)
        {
            object value;
            return o.TryGetValue(name, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture).Trim() : null;
        }
    }

    /// <summary>
    /// The UV set a generated look was made for (T8-3). A generated look's textures lie in
    /// Custom/Atom/Person/Textures/VarManager/&lt;Creator&gt;/&lt;Look&gt;/ next to the look's job file,
    /// whose <c>uvSet</c> parameter names the UV set; the plugin finds that folder from the texture
    /// paths a Person wears, so it works however the preset was loaded.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over text, no System.IO, C# 7.3.</remarks>
    public static class LookUvSet
    {
        /// <summary>Where generated looks' textures live in the VaM folder.</summary>
        public const string TexturesRoot = "Custom/Atom/Person/Textures/VarManager/";

        /// <summary>The look job's parameter naming the UV set its textures are made for.</summary>
        public const string Parameter = "uvSet";

        /// <summary>
        /// The generated look folder of a texture path a Person wears
        /// ("Custom/Atom/Person/Textures/VarManager/Creator/Look"), or null when the path isn't one of a
        /// generated look's files. Back slashes, a leading "./" or "/", and a full path into a VaM
        /// folder ("E:/VaM/Custom/...") are accepted; a package reference ("Creator.Package.1:/Custom/...")
        /// isn't a generated look, which is never in a package.
        /// </summary>
        public static string GeneratedFolder(string url)
        {
            if (string.IsNullOrEmpty(url))
                return null;
            var path = url.Replace('\\', '/').Trim();
            var at = path.IndexOf(TexturesRoot, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return null;
            if (at > 0)
            {
                var prefix = path.Substring(0, at);
                if (!prefix.EndsWith("/", StringComparison.Ordinal))
                    return null;
                var colon = prefix.IndexOf(":/", StringComparison.Ordinal);
                // "E:/VaM/" is a drive; "Creator.Package.1:/" or "SELF:/" names a package.
                if (colon >= 0 && colon != 1)
                    return null;
            }
            // A ".." segment anywhere could lead out of the folder: never follow it.
            if (path.Split('/').Any(s => s.Trim() == ".."))
                return null;
            path = path.Substring(at);
            var slash = path.LastIndexOf('/');
            var folder = path.Substring(0, slash);
            // Creator and Look below the root: at least two more folders.
            var below = folder.Substring(TexturesRoot.Length - 1).Trim('/');
            if (below.Split('/').Length < 2)
                return null;
            return folder;
        }

        /// <summary>The file name of a path: the text after the last slash.</summary>
        public static string FileName(string url)
        {
            var path = (url ?? "").Replace('\\', '/');
            var slash = path.LastIndexOf('/');
            return slash < 0 ? path : path.Substring(slash + 1);
        }

        /// <summary>
        /// The <c>uvSet</c> of a look job file when the job made <paramref name="textureFile"/> (one of
        /// its inputs has that file name, case ignored); null when it didn't, when the job names no UV
        /// set (looks from before T8-3), or when the text isn't a job file.
        /// </summary>
        public static string FromJob(string jobJson, string textureFile)
        {
            Dictionary<string, object> root;
            try
            {
                root = JsonLite.Parse(jobJson) as Dictionary<string, object>;
            }
            catch (FormatException)
            {
                return null;
            }
            if (root == null)
                return null;
            object inputs;
            if (!string.IsNullOrEmpty(textureFile))
            {
                if (!root.TryGetValue("inputs", out inputs) || !(inputs is List<object>))
                    return null;
                var made = ((List<object>)inputs).OfType<string>().Any(i => string.Equals(FileName(i), textureFile, StringComparison.OrdinalIgnoreCase));
                if (!made)
                    return null;
            }
            object parameters;
            if (!root.TryGetValue("parameters", out parameters) || !(parameters is Dictionary<string, object>))
                return null;
            object value;
            if (!((Dictionary<string, object>)parameters).TryGetValue(Parameter, out value) || !(value is string))
                return null;
            var uvSet = ((string)value).Trim();
            return uvSet.Length == 0 ? null : uvSet;
        }

        /// <summary>
        /// The warning when a Person's character uses another UV set than the look on it: names both
        /// UV sets, and the characters known to use the look's (or says none is known yet).
        /// </summary>
        public static string Warning(string person, string character, string personUvSet, string lookUvSet, string look, List<string> candidates)
        {
            var text = "UV set mismatch on " + person + ": the look " + look + " is made for the UV set \"" + CharacterUvSets.Normalize(lookUvSet)
                + "\", but the character " + character + " uses \"" + CharacterUvSets.Normalize(personUvSet) + "\", so the textures won't line up.";
            if (candidates == null || candidates.Count == 0)
                return text + " No character known to use \"" + CharacterUvSets.Normalize(lookUvSet) + "\" was found; pick one in the Character list.";
            return text + " Characters that use it: " + string.Join(", ", candidates.ToArray()) + ". Press \"Switch character to the look's UV set\" in Var Manager, or pick one in the Character list.";
        }
    }
}
