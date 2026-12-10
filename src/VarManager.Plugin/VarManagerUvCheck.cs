using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MVR.FileManagementSecure;
using UnityEngine;
using VarManager.Core.Shared;

namespace VarManager.Plugin
{
    /// <summary>
    /// The UV set check (Phase 2 T8-3). A generated look's textures are made for one UV set, and a VaM
    /// preset that only sets textures keeps the Person's character, which may use another. Every few
    /// seconds this looks at each Person: when its textures come from a generated look
    /// (Custom/Atom/Person/Textures/VarManager/...) whose job file names a UV set, and the character
    /// uses another, it warns once, naming both, and offers to switch to a character that uses the
    /// look's UV set. It works however the preset was loaded (VaM's own preset menu included).
    /// </summary>
    /// <remarks>
    /// It also writes which UV set each character uses to Saves/PluginData/VarManager/characters.json
    /// (docs/bridge.md) for the desktop app, whenever that list changes. Only reads the scene; the
    /// only change it makes is the character switch, when asked. Same old C# as the rest of the plugin.
    /// </remarks>
    public class VarManagerUvCheck
    {
        private const float Interval = 2f;

        private static readonly string[] Zones = { "face", "torso", "limbs", "genitals" };
        private static readonly string[] Maps = { "Diffuse", "Specular", "Gloss", "Normal", "Decal", "Detail" };

        private readonly Dictionary<string, string> _seen = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);
        private readonly JSONStorableString _status;
        private float _next;
        private string _charactersWritten;
        private string _warnedAtom;
        private string _warnedUvSet;

        public VarManagerUvCheck(JSONStorableString status)
        {
            _status = status;
        }

        /// <summary>Called every frame; checks the Persons every <see cref="Interval"/> seconds.</summary>
        public void Tick()
        {
            if (Time.time < _next)
                return;
            _next = Time.time + Interval;
            Check(false);
        }

        /// <summary>Checks every Person now; <paramref name="force"/> checks even the ones that haven't changed.</summary>
        public void Check(bool force)
        {
            List<Atom> persons;
            try
            {
                persons = SuperController.singleton.GetAtoms().Where(a => a != null && a.type == "Person").ToList();
            }
            catch (Exception e)
            {
                Once("Var Manager: couldn't list the Persons for the UV set check: " + e.Message);
                return;
            }
            var warnings = new List<string>();
            var present = new HashSet<string>(StringComparer.Ordinal);
            string firstAtom = null, firstUvSet = null;
            foreach (var atom in persons)
            {
                present.Add(atom.uid);
                try
                {
                    string lookUvSet;
                    var warning = CheckPerson(atom, force, out lookUvSet);
                    if (warning != null)
                    {
                        warnings.Add(warning);
                        if (firstAtom == null)
                        {
                            firstAtom = atom.uid;
                            firstUvSet = lookUvSet;
                        }
                    }
                }
                catch (Exception e)
                {
                    Once("Var Manager: UV set check of " + atom.uid + " failed: " + e.Message);
                }
            }
            foreach (var gone in _seen.Keys.Where(k => !present.Contains(k)).ToList())
                _seen.Remove(gone);
            _warnedAtom = firstAtom;
            _warnedUvSet = firstUvSet;
            if (_status != null)
                _status.val = warnings.Count == 0 ? "UV set check: no Person wears a generated look made for another UV set." : string.Join("\n\n", warnings.ToArray());
        }

        /// <summary>
        /// The warning for one Person, or null when its look fits its character (or isn't a generated
        /// look with a known UV set). Logs a warning the first time it appears for that Person's
        /// character and textures.
        /// </summary>
        private string CheckPerson(Atom atom, bool force, out string lookUvSet)
        {
            lookUvSet = null;
            var selector = atom.GetStorableByID("geometry") as DAZCharacterSelector;
            var character = selector == null ? null : selector.selectedCharacter;
            if (character == null)
                return null; // still loading
            Record(selector);

            var textures = atom.GetStorableByID("textures");
            if (textures == null)
                return null;
            var urls = new List<string>();
            foreach (var zone in Zones)
            {
                foreach (var map in Maps)
                {
                    var param = textures.GetUrlJSONParam(zone + map + "Url");
                    urls.Add(param == null ? "" : param.val ?? "");
                }
            }
            var signature = (character.displayName ?? "") + "|" + (character.UVname ?? "") + "|" + string.Join("|", urls.ToArray());
            string before;
            var changed = !_seen.TryGetValue(atom.uid, out before) || before != signature;
            _seen[atom.uid] = signature;

            string look = null;
            foreach (var url in urls)
            {
                var folder = LookUvSet.GeneratedFolder(url);
                if (folder == null)
                    continue;
                var uvSet = UvSetOf(folder, LookUvSet.FileName(url));
                if (uvSet != null)
                {
                    lookUvSet = uvSet;
                    look = folder.Substring(LookUvSet.TexturesRoot.Length);
                    break;
                }
            }
            var personUvSet = character.UVname;
            if (lookUvSet == null || CharacterUvSets.Normalize(personUvSet).Length == 0 || CharacterUvSets.Same(lookUvSet, personUvSet))
                return null;

            var candidates = Candidates(selector, lookUvSet, character.isMale);
            var warning = LookUvSet.Warning(atom.uid, character.displayName, personUvSet, lookUvSet, look, candidates);
            if (changed || force)
                SuperController.LogMessage("Var Manager: " + warning);
            return warning;
        }

        /// <summary>The <c>uvSet</c> of the job file in <paramref name="folder"/> that made <paramref name="file"/>; null when none names one.</summary>
        private static string UvSetOf(string folder, string file)
        {
            if (!FileManagerSecure.DirectoryExists(folder))
                return null;
            foreach (var name in FileManagerSecure.GetFiles(folder, "job_*.json"))
            {
                var path = Child(folder, name);
                var uvSet = LookUvSet.FromJob(FileManagerSecure.ReadAllText(path), file);
                if (uvSet != null)
                    return uvSet;
            }
            return null;
        }

        /// <summary>The characters of the Person's gender that use <paramref name="uvSet"/>, by name.</summary>
        private static List<string> Candidates(DAZCharacterSelector selector, string uvSet, bool isMale)
        {
            var known = new List<CharacterUvSet>();
            foreach (var c in AllCharacters(selector))
            {
                if (c.isMale == isMale)
                    known.Add(new CharacterUvSet { Character = c.displayName, UvSet = c.UVname });
            }
            return CharacterUvSets.CharactersFor(known, uvSet);
        }

        private static List<DAZCharacter> AllCharacters(DAZCharacterSelector selector)
        {
            var all = new List<DAZCharacter>();
            if (selector.femaleCharacters != null)
                all.AddRange(selector.femaleCharacters.Where(c => c != null));
            if (selector.maleCharacters != null)
                all.AddRange(selector.maleCharacters.Where(c => c != null));
            return all;
        }

        /// <summary>Writes characters.json when the characters or their UV sets differ from what was written last.</summary>
        private void Record(DAZCharacterSelector selector)
        {
            var pairs = AllCharacters(selector)
                .Where(c => !string.IsNullOrEmpty(c.displayName))
                .Select(c => new CharacterUvSet { Character = c.displayName, UvSet = c.UVname ?? "", Gender = c.isMale ? CharacterUvSets.Male : CharacterUvSets.Female })
                .ToList();
            if (pairs.Count == 0)
                return;
            var signature = CharacterUvSets.ToJson(pairs, "");
            if (signature == _charactersWritten)
                return;
            try
            {
                FileManagerSecure.CreateDirectory(PluginQueue.Folder);
                FileManagerSecure.WriteAllText(CharacterUvSets.FilePath,
                    CharacterUvSets.ToJson(pairs, DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)));
                _charactersWritten = signature;
            }
            catch (Exception e)
            {
                Once("Var Manager: couldn't write " + CharacterUvSets.FilePath + ": " + e.Message);
                _charactersWritten = signature; // don't try again every few seconds
            }
        }

        /// <summary>
        /// Switches the warned Person's character to the first one (by name) of its gender that uses the
        /// look's UV set. Morphs, textures, hair and clothing stay as VaM keeps them when you pick a
        /// character in its Character list.
        /// </summary>
        public void Switch()
        {
            Check(true);
            if (_warnedAtom == null)
            {
                SuperController.LogMessage("Var Manager: no Person wears a generated look made for another UV set; nothing to switch.");
                return;
            }
            var atom = SuperController.singleton.GetAtomByUid(_warnedAtom);
            var selector = atom == null ? null : atom.GetStorableByID("geometry") as DAZCharacterSelector;
            var current = selector == null ? null : selector.selectedCharacter;
            if (current == null)
            {
                SuperController.LogMessage("Var Manager: " + _warnedAtom + " has no character loaded yet; try again in a moment.");
                return;
            }
            var name = Candidates(selector, _warnedUvSet, current.isMale).FirstOrDefault();
            if (name == null)
            {
                SuperController.LogMessage("Var Manager: no character of " + _warnedAtom + "'s gender uses the UV set \"" + CharacterUvSets.Normalize(_warnedUvSet) + "\"; pick one in the Character list.");
                return;
            }
            try
            {
                selector.SelectCharacterByName(name, false);
                SuperController.LogMessage("Var Manager: switched " + _warnedAtom + " from " + current.displayName + " to " + name + ", which uses the UV set \"" + CharacterUvSets.Normalize(_warnedUvSet) + "\".");
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't switch " + _warnedAtom + "'s character to " + name + ": " + e.Message);
            }
            _seen.Remove(_warnedAtom);
        }

        private void Once(string message)
        {
            if (_logged.Add(message))
                SuperController.LogError(message);
        }

        /// <summary>A listed name as a full path, whether VaM returned the full path or only the name.</summary>
        private static string Child(string dir, string name)
        {
            var normalized = name.Replace('\\', '/');
            if (normalized.IndexOf(":/", StringComparison.Ordinal) >= 0 || normalized.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                return normalized;
            return dir.TrimEnd('/') + "/" + normalized.TrimStart('/');
        }
    }
}
